// Copyright (c) Microsoft. All rights reserved.
namespace Microsoft.Azure.Devices.Edge.Test.Common.Linux
{
    using System;
    using System.ComponentModel;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Serilog;

    class SnapServiceManager : IServiceManager
    {
        enum ServiceStatus
        {
            Running,
            Stopped
        }

        public async Task StartAsync(CancellationToken token)
        {
            await Process.RunAsync("snap", $"start azure-iot-edge.aziot-edged", token);
            await this.WaitForStatusAsync(ServiceStatus.Running, token);
        }

        public async Task StopAsync(CancellationToken token)
        {
            await Process.RunAsync("snap", $"stop azure-iot-edge.aziot-edged", token);
            await this.WaitForStatusAsync(ServiceStatus.Stopped, token);
        }

        public async Task ConfigureAsync(CancellationToken token)
        {
            var config = await File.ReadAllTextAsync(this.ConfigurationPath(), token);
            await RunSnapAsync("set", "azure-iot-edge", token, $"raw-config={config}");

            // `snap set azure-iot-edge raw-config=...` calls `iotedge config apply`, which, for snaps, only restarts
            // aziot-edged, not identityd, keyd, certd, or tpmd. The identity service components need to refresh their
            // config, so we'll force-restart them.
            await RunSnapAsync("stop", "azure-iot-edge.aziot-edged", token);
            await RunSnapAsync("restart", "azure-iot-identity", token);
            await CheckIdentitySocketsAsync(token, wait: true);
            await RunSnapAsync("start", "azure-iot-edge.aziot-edged", token);
        }

        public string ConfigurationPath() =>
            "/var/snap/azure-iot-identity/current/shared/config/aziot/config-e2e.toml";
        public string GetCliName() => "azure-iot-edge.iotedge";

        static async Task RunSnapAsync(string operation, string target, CancellationToken token, params string[] options)
        {
            // Both the arguments and hook output can contain credentials.
            try
            {
                await Process.RunAsync("snap", new[] { operation, target }.Concat(options).ToArray(), token, logCommand: false, logOutput: false);
            }
            catch (Win32Exception ex)
            {
                Log.Error($"Snap {operation} for {target} failed (exit or native error {ex.NativeErrorCode})");
                if (operation == "restart" && !token.IsCancellationRequested)
                {
                    try
                    {
                        await CheckIdentitySocketsAsync(token, wait: false);
                    }
                    catch (Exception)
                    {
                        // Best-effort diagnostics must not replace the restart failure.
                        Log.Warning("Could not collect identity socket states");
                    }
                }

                throw;
            }
        }

        static async Task CheckIdentitySocketsAsync(CancellationToken token, bool wait)
        {
            // The daemons can be idle until socket activation. These tests do not use TPM.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(wait ? 15 : 3));
            foreach (string service in new[] { "keyd", "certd", "identityd" })
            {
                string unit = $"snap.azure-iot-identity.{service}.unix.socket";
                string state = "unknown";
                try
                {
                    while (true)
                    {
                        string[] output = await Process.RunAsync("systemctl", $"show -p ActiveState --value {unit}", deadline.Token, logCommand: false, logOutput: false);
                        state = output.FirstOrDefault() is "active" or "activating" or "inactive" or "deactivating" or "failed" ? output[0] : "unknown";
                        if (!wait || state == "active")
                        {
                            break;
                        }

                        await Task.Delay(500, deadline.Token);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException($"Timed out checking {unit} (last state: {state})");
                }
                catch (Win32Exception ex)
                {
                    Log.Error($"Could not query {unit} (exit or native error {ex.NativeErrorCode})");
                    throw;
                }

                if (!wait)
                {
                    Log.Warning($"{unit}: {state}");
                }
            }
        }

        async Task WaitForStatusAsync(ServiceStatus desired, CancellationToken token)
        {
            Func<string, bool> stateMatchesDesired = desired switch
            {
                ServiceStatus.Running => s => s == "active",
                ServiceStatus.Stopped => s => s == "inactive",
                _ => throw new NotImplementedException($"No handler for {desired}"),
            };

            while (true)
            {
                string[] output = await Process.RunAsync("snap", "services azure-iot-edge.aziot-edged", token);
                string state = output.Last().Split(" ", StringSplitOptions.RemoveEmptyEntries)[2];
                if (stateMatchesDesired(state))
                {
                    break;
                }

                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
    }
}
