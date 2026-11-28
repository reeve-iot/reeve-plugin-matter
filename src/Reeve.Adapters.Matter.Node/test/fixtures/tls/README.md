# TLS test fixtures

Throwaway certificates and keys for the border router client tests. They protect nothing and are not used outside the tests.

| File | Contents |
|---|---|
| `ca.pem` | Test CA (`CN=Reeve test border router CA`) that signed the two server certificates |
| `server.pem`, `server.key` | Server certificate for `127.0.0.1` and `localhost` |
| `wrong-host.pem`, `wrong-host.key` | Server certificate valid only for `elsewhere.test`, to exercise host-name mismatch |
| `other-ca.pem` | An unrelated CA, to exercise an untrusted issuer |
