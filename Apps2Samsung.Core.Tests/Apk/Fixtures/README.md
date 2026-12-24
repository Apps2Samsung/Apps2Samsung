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
