# YTDownloader

YTDownloader is a Windows desktop application for downloading video, audio, and playlist content through a native WinForms interface.

## Download

Official installers are published through the public binary-only release channel:

https://github.com/JJDing-Louis/YTDownloader-Release/releases

Each release includes:

- `YTDownloader_Setup_v<version>.exe`
- `SHA256SUMS.txt`
- generated release notes from the commit history

## System Requirements

- Windows 10 version 1809 or later
- x64 processor
- Internet access for downloading media and metadata

Release builds are published as self-contained `win-x64` builds, so a separate .NET Desktop Runtime installation should not be required.

## Documentation

- [User Guide](docs/USER_GUIDE.md)
- [Release Process](docs/RELEASE.md)
- [Changelog](CHANGELOG.md)
- [Privacy Notice](PRIVACY.md)
- [License](LICENSE.md)

## Development

```powershell
dotnet restore YTDownloader.sln
dotnet build YTDownloader.sln -c Release
dotnet test YTDownloaderTest/YTDownloaderTest.csproj -c Release
```

## License

YTDownloader is distributed under the [YTDownloader End User License Agreement](LICENSE.md). You may install and use the official application for personal, learning, backup, and other non-commercial purposes. Commercial use, redistribution, product bundling, paid packaging, and commercial service use are not permitted. No commercial license is offered.

The source repository is private. No source-code license is granted unless J.J.Ding gives express written permission.
