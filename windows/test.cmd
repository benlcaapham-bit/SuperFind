@echo off
rem Bien dich va chay kiem thu. File thu duoc tao trong thu muc test-work.
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /nowarn:649 /unsafe /optimize+ /platform:x64 /codepage:65001 /out:Tests.exe src\Native.cs src\FileIndex.cs src\Indexer.cs src\Glass.cs src\Tests.cs || exit /b 1
if not exist test-work mkdir test-work
.\Tests.exe test-work
