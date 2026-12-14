use std::collections::BTreeMap;
use std::fs::{self, File, OpenOptions};
use std::io::{self, Write};
use std::os::unix::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};

use anyhow::Context;

const VERSION: u32 = 1;

#[derive(serde::Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
struct ResumeList {
    version: u32,
    identity: String,
    modules: BTreeMap<String, String>,
}

pub(crate) struct ResumeState {
    dir: PathBuf,
    list: ResumeList,
    dirty: bool,
}

impl ResumeState {
    pub(crate) fn open(dir: &Path, identity: String) -> anyhow::Result<Self> {
        anyhow::ensure!(
            dir.is_absolute() && dir.is_dir(),
            "resume directory must be an existing absolute path"
        );
        let mut state = Self {
            dir: dir.to_owned(),
            list: ResumeList {
                version: VERSION,
                identity,
                modules: BTreeMap::new(),
            },
            dirty: false,
        };

        let path = dir.join("resume.json");
        let reason = match fs::read(&path) {
            Ok(data) => match serde_json::from_slice::<ResumeList>(&data) {
                Ok(list) if list.is_valid() => {
                    if list.identity == state.list.identity {
                        state.list = list;
                        return Ok(state);
                    }
                    "list belongs to another provisioning identity"
                }
                _ => "list is invalid or has an unsupported version",
            },
            Err(err) if err.kind() == io::ErrorKind::NotFound => {
                log::info!("IoT Edge resume: list is missing; using normal startup");
                return Ok(state);
            }
            Err(err) => {
                log::warn!("IoT Edge resume: could not read list: {err}");
                "list is unreadable"
            }
        };

        log::warn!("IoT Edge resume: {reason}; using normal startup");
        // Replace rejected state so it cannot become eligible again on a later boot.
        state.dirty = true;
        state
            .flush()
            .context("could not replace rejected resume list")?;
        Ok(state)
    }

    pub(crate) fn ordered_modules(&self, agent: &str) -> Vec<(&str, &str)> {
        let mut modules = Vec::with_capacity(self.list.modules.len());
        modules.extend(
            self.list
                .modules
                .iter()
                .filter(|(name, _)| name.as_str() != agent)
                .map(|(name, id)| (name.as_str(), id.as_str())),
        );
        if let Some((name, id)) = self.list.modules.get_key_value(agent) {
            modules.push((name, id));
        }
        modules
    }

    pub(crate) fn record(&mut self, name: String, id: String) -> anyhow::Result<()> {
        anyhow::ensure!(
            !name.is_empty() && valid_container_id(&id),
            "invalid resume entry"
        );
        if self.list.modules.get(&name) != Some(&id) {
            self.list.modules.insert(name, id);
            self.dirty = true;
        }
        self.flush()
    }

    pub(crate) fn invalidate(&mut self, name: &str) -> anyhow::Result<()> {
        if self.list.modules.remove(name).is_some() {
            self.dirty = true;
        }
        // Retry any unsynced write, even if this entry was already removed in memory.
        self.flush()
    }

    fn flush(&mut self) -> anyhow::Result<()> {
        if !self.dirty {
            return Ok(());
        }

        let tmp = self.dir.join(".resume.json.tmp");
        match fs::remove_file(&tmp) {
            Ok(()) => (),
            Err(err) if err.kind() == io::ErrorKind::NotFound => (),
            Err(err) => return Err(err.into()),
        }
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .mode(0o600)
            .open(&tmp)?;
        serde_json::to_writer(&mut file, &self.list)?;
        file.flush()?;
        file.sync_all()?;
        fs::rename(tmp, self.dir.join("resume.json"))?;
        File::open(&self.dir)?.sync_all()?;
        self.dirty = false;
        Ok(())
    }
}

impl ResumeList {
    fn is_valid(&self) -> bool {
        self.version == VERSION
            && !self.identity.is_empty()
            && self
                .modules
                .iter()
                .all(|(name, id)| !name.is_empty() && valid_container_id(id))
    }
}

pub(crate) fn valid_container_id(id: &str) -> bool {
    id.len() == 64
        && id
            .bytes()
            .all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c))
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;

    pub(crate) struct TestDir(pub(crate) PathBuf);

    impl TestDir {
        pub(crate) fn new() -> Self {
            use std::sync::atomic::{AtomicUsize, Ordering};
            static NEXT: AtomicUsize = AtomicUsize::new(0);
            let path = std::env::temp_dir().join(format!(
                "iotedge-resume-{}-{}",
                std::process::id(),
                NEXT.fetch_add(1, Ordering::Relaxed),
            ));
            fs::create_dir(&path).unwrap();
            Self(path)
        }

        pub(crate) fn open(&self, identity: &str) -> ResumeState {
            ResumeState::open(&self.0, identity.to_owned()).unwrap()
        }
    }

    impl Drop for TestDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn persists_exact_ids_and_orders_agent_last() {
        let dir = TestDir::new();
        let mut state = dir.open("device-a");
        let id = "a".repeat(64);
        let agent_id = "b".repeat(64);
        state
            .record("edgeAgent".to_owned(), agent_id.clone())
            .unwrap();
        state.record("sensor".to_owned(), id.clone()).unwrap();
        let state = dir.open("device-a");
        assert_eq!(
            state.ordered_modules("edgeAgent"),
            [("sensor", id.as_str()), ("edgeAgent", agent_id.as_str())]
        );
    }

    #[test]
    fn invalidation_survives_reopen() {
        let dir = TestDir::new();
        let mut state = dir.open("device-a");
        state.record("sensor".to_owned(), "a".repeat(64)).unwrap();
        state.invalidate("sensor").unwrap();
        assert!(dir.open("device-a").ordered_modules("edgeAgent").is_empty());
    }

    #[test]
    fn rejected_identity_does_not_restore_entries_if_identity_changes_back() {
        let dir = TestDir::new();
        let mut state = dir.open("device-a");
        state.record("sensor".to_owned(), "a".repeat(64)).unwrap();
        assert!(dir.open("device-b").ordered_modules("edgeAgent").is_empty());
        assert!(dir.open("device-a").ordered_modules("edgeAgent").is_empty());
    }

    #[test]
    fn corrupt_state_is_reset_and_incomplete_temporary_write_is_ignored() {
        let dir = TestDir::new();
        fs::write(dir.0.join("resume.json"), "{").unwrap();
        let mut state = dir.open("device-a");
        assert!(state.ordered_modules("edgeAgent").is_empty());
        state.record("sensor".to_owned(), "a".repeat(64)).unwrap();
        fs::write(dir.0.join(".resume.json.tmp"), "{").unwrap();
        assert_eq!(dir.open("device-a").ordered_modules("edgeAgent").len(), 1);
        state.invalidate("sensor").unwrap();
    }

    #[test]
    fn failed_invalidation_is_retried_before_reporting_success() {
        let dir = TestDir::new();
        let mut state = dir.open("device-a");
        state.record("sensor".to_owned(), "a".repeat(64)).unwrap();
        let tmp = dir.0.join(".resume.json.tmp");
        fs::create_dir(&tmp).unwrap();
        assert!(state.invalidate("sensor").is_err());
        assert_eq!(dir.open("device-a").ordered_modules("edgeAgent").len(), 1);
        fs::remove_dir(tmp).unwrap();
        state.invalidate("sensor").unwrap();
        assert!(dir.open("device-a").ordered_modules("edgeAgent").is_empty());
    }
}
