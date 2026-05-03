# YTDownloader

YTDownloader is a Windows desktop application for downloading video and audio media and managing download tasks and download history.

This repository is the public download channel for YTDownloader. It contains release files only. The source repository is private.

## Download

Download the latest installer from GitHub Releases:

https://github.com/JJDing-Louis/YTDownloader-Release/releases/latest

Each release includes:

- `YTDownloader_Setup_v<version>.exe`
- `SHA256SUMS.txt`

## Verify Installer

```powershell
Get-FileHash .\YTDownloader_Setup_v<version>.exe -Algorithm SHA256
```

Compare the output with the matching line in `SHA256SUMS.txt`.

## License

YTDownloader is distributed under the YTDownloader End User License Agreement. You may install and use the official application for personal, learning, backup, and other non-commercial purposes.

Commercial use, redistribution, product bundling, paid packaging, and commercial service use are not permitted. No commercial license is offered.

See [LICENSE.md](LICENSE.md).

## Privacy

YTDownloader runs locally and does not intentionally include telemetry, analytics, tracking pixels, advertising identifiers, or behavior tracking.

See [PRIVACY.md](PRIVACY.md).
