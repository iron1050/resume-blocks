# Resume Blocks

A small Windows app for tailoring resumes. Keep every job, project and bullet in one library, drag the ones you want into a resume, and export a PDF in one of four standard CS templates.

I vibe coded this because I wanted an easier way to edit my resume.

## Download

Get it from [Releases](https://github.com/iron1050/resume-blocks/releases). Most PCs are x64; Snapdragon ones are arm64.

| File | What it is |
|---|---|
| `ResumeBlocks-Setup-x64.exe` | Installer. **Pick this if you're not sure.** No administrator rights needed. |
| `ResumeBlocks-Portable-x64.zip` | Unzip it and run `Resume Blocks.exe`. |
| `ResumeBlocks-x64.msix` | Windows package. First, as administrator, import `ResumeBlocks.cer` into Local Machine > Trusted People. |

The app isn't signed by a paid certificate, so Windows may say "Windows protected your PC". Choose **More info > Run anyway**. PCs with Smart App Control on may block it.

## Your data

Your library is `Documents\Resume Blocks\library.json`, with the previous session's copy in `library.backup.json`. The portable version uses the same folder.

Uninstalling the Setup or MSIX version removes the app, its settings and your OpenRouter key. Your library stays in Documents.

Importing old resumes is optional and needs your own [OpenRouter](https://openrouter.ai) key. The text of the PDFs you pick is sent to the model you choose. Nothing else leaves your PC.

## Build it

You need the .NET 10 SDK and PowerShell 7, plus Inno Setup 6 for the installer (`winget install JRSoftware.InnoSetup`).

    pwsh Package\build.ps1

It asks which PCs and which format, and puts the result in `dist`. To skip the questions, pass options:

    pwsh Package\build.ps1 -Arch arm64 -Format zip

The version number is in `ResumeBlocks\ResumeBlocks.csproj`.

- `Layout.cs` holds the four resume templates and lays out pages; the preview and the PDF both draw its output.
- `Pdf.cs` writes the PDF.
- `Import.cs` reads PDFs, has a model on OpenRouter sort the text, and reads the result.
- `Drag.cs` moves blocks.
- `Palette.cs` is the Ctrl+K search.

## License

[MIT](LICENSE). The app also includes, under their own licenses:

- [PdfPig](https://github.com/UglyToad/PdfPig), Apache 2.0 (`Package\licenses`)
- CMU Serif, SIL Open Font License, and XCharter, Bitstream's free license (`ResumeBlocks\Fonts`)
- .NET, in the downloads
