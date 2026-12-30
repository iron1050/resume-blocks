# Resume Blocks

Native Windows app (C#, WPF, .NET 10, one third-party package: PdfPig, for reading PDFs).

Run `App\Resume Blocks.exe`. It needs the .NET 10 Desktop Runtime.

Your library is `Documents\Resume Blocks\library.json`, with the previous session's copy in `library.backup.json`.

To rebuild after changing the code, from this folder:

    dotnet publish ResumeBlocks -c Release -p:DebugType=none -o App

To build an installable package, `dist\ResumeBlocks.msix`:

    pwsh Package\build.ps1

It's signed with a certificate made on your PC, so Windows has to trust `dist\ResumeBlocks.cer` once before installing: as administrator, import it into Local Machine > Trusted People. Uninstalling removes the app, its settings and the OpenRouter key. Your library stays in Documents.
- `Layout.cs` holds the four resume templates and lays out pages; the preview and the PDF both draw its output.
- `Pdf.cs` writes the PDF.
- `Import.cs` reads PDFs, has a model on OpenRouter sort the text, and reads the result.
- `Drag.cs` moves blocks.
- `Palette.cs` is the Ctrl+K search.
- `Fonts\` has CMU Serif (Open Font License) and XCharter (Bitstream's free license), built into the app and embedded in exported PDFs.
