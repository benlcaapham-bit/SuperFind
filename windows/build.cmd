@echo off
rem Bien dich bang trinh bien dich co san trong Windows, khong can cai gi them.
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /unsafe /optimize+ /platform:x64 /codepage:65001 /target:winexe /win32manifest:app.manifest /win32icon:app.ico ^
 /r:System.dll /r:System.Core.dll /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
 /out:SuperFind.exe src\Native.cs src\FileIndex.cs src\Indexer.cs src\Shell.cs src\Glass.cs src\Ui.cs src\Program.cs
