# AsmProbe

TLS logging proxy between **ASM300** and an i-PRO / Panasonic NVR. Purpose: read the (normally encrypted) messages
ASM300 and the NVR exchange, so the protocol can be studied. It does not change anything in the traffic.

```
ASM300 PC  --TLS-->  AsmProbe (this PC)  --TLS-->  real NVR
```

## Use

1. Build: `dotnet build Tools/AsmProbe -c Release` (or open it in Visual Studio).
2. On a separate PC (or the same one, on another IP) run, as administrator if the port is below 1024:

   ```
   AsmProbe.exe --nvr 192.168.8.240:443 --listen 0.0.0.0:443 --out logs
   ```

3. In ASM300 change the NVR address to the IP of the PC running AsmProbe, then use ASM300 as usual:
   log in, open the camera list, start live view, start playback.
4. Read `logs\*.log` (one file per connection). Lines starting with `#` are notes; the rest are the messages,
   `ASM300 -> NVR` and `NVR -> ASM300`.

Notes:
- If the log says `TLS handshake with ASM300 FAILED`, ASM300 refuses the certificate of AsmProbe. Tell the developer;
  that decides which approach is possible.
- Passwords are masked in the log (Authorization headers and fields named password/passwd/pwd/pass). Use `--raw` only
  for yourself. **Check a log before sending it to anybody.**
- Video is UDP sent by the NVR straight to the ASM300 PC; it does not pass through this tool.
- Certificate: a local CA and a proxy certificate signed by it are created in the log folder (asmproxy-ca.cer = install it on the ASM300 PC, Trusted Root Certification Authorities). If that fails, create a PFX with OpenSSL (the message shows
  the commands) and pass it with `--pfx file.pfx` (empty password).
