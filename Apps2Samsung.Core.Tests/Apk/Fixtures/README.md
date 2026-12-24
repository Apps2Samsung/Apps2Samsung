# Test APKs

These small APKs are the test files of the TizenForge APK wrapper
(https://github.com/TizenForge/apk-wrapper, `tests/fixtures`, GPL-3.0-only, Copyright (C) 2026
TizenForge contributors), copied unchanged. Their `make.sh` there shows how they are made. Using
the same files keeps Apps2Samsung reading an APK the way TizenForge's own tool does.

| File | What it is |
| --- | --- |
| `v2-v3.apk` | `org.example.Test` 1.7 (version code 7), min SDK 21, target 33, code for armeabi-v7a and x86, an icon of 4 and of 8 pixels |
| `v1.apk` | The same app for target 28, signed with scheme v1 only |
| `split-base.apk`, `split-abi.apk`, `split-density.apk` | One app in three parts: the base, the armeabi-v7a libraries, and a 12 pixel icon |
| `v1-v2.apk`, `v2-ec.apk`, `v2-two.apk` | Signed with scheme v2: an RSA key, an EC key, and both |
| `rotated.apk`, `rotated-33.apk` | Scheme v3 with a key rotation from the old key to the new one: for every Android version, and only from Android 13 on |
| `old.der`, `new.der`, `ec.der` | The certificates of the keys that signed them |
| `v1-ec.apk`, `v1-md5.apk`, `v1-target33.apk` | Scheme v1 only: an EC key, an RSA key with an MD5 certificate, and an app for target 33, which Android refuses with v1 alone |
| `split-abi-ec.apk`, `split-abi-update.apk` | Parts that do not belong to `split-base.apk`: another signer, and another version |
| `md5.der` | The certificate of `v1-md5.apk` |
