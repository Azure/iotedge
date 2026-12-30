# List Modules

The workload *List Modules* API returns only the calling module. The daemon
authenticates the caller using the Unix socket peer PID and the container
runtime. Access to the socket alone does not authorize a caller. Use the
management *List Modules* API for the device-wide inventory.

## Request
```
GET /modules?api-version={version}
```

`version` must be at least `2018-06-28`. `/modules/` is also accepted.

## Response
```
200 OK

content-type: application/json
```

Callers without a peer PID or a matching module receive `403 Forbidden`.

### Response body

The `modules` array contains exactly one entry: the authenticated caller.

```
{
    "modules": [
        {
            "id": "id",
            "name": "string",
            "type": "string",
            "config": {
                "settings": json,
                "env": [
                    {
                        "key": "string",
                        "value": "string,
                    }
                ]
            },
            "status": {
                "startTime": "string",
                "exitStatus: {
                    "exitTime": "string",
                    "statusCode": "string"
                },
                "runtimeStatus": {
                    "status": "string",
                    "description": "string"
                }
            }
        }
    ]
}
```
