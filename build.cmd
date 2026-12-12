@echo off
setlocal
cd /d "%~dp0"
set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework 4.8 is required.
  exit /b 1
)
if not exist bin mkdir bin
set "FLAGS=/nologo /langversion:5 /codepage:65001 /optimize+ /warnaserror+ /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.Xml.dll /r:System.Drawing.dll"
set "APPEARANCE=/win32icon:assets\SakuraRss.ico /resource:assets\SakuraRss.ico,SakuraRss.SakuraRss.ico"
set "APP=src\DdeClient.cs src\Feed.cs src\Quotes.cs src\MainForm.cs src\Board.cs src\Workbook.cs src\Version.cs"
"%CSC%" %FLAGS% /target:winexe %APPEARANCE% /win32manifest:app.manifest /out:bin\SakuraRss.exe %APP%
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /target:exe /win32icon:assets\SakuraRss.ico /r:System.Web.Extensions.dll /out:bin\SakuraRssCli.exe src\DdeClient.cs src\Quotes.cs src\Cli.cs src\Version.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /target:library /out:bin\SakuraRss.Core.dll src\DdeClient.cs src\Feed.cs src\Quotes.cs src\Workbook.cs src\Version.cs
if errorlevel 1 exit /b 1
echo Built bin\SakuraRss.exe, bin\SakuraRssCli.exe and bin\SakuraRss.Core.dll
if /i not "%~1"=="test" exit /b 0
if not exist bin\tests mkdir bin\tests
"%CSC%" %FLAGS% /out:bin\tests\QuotesTest.exe src\Quotes.cs tests\QuotesTest.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /out:bin\tests\WorkbookTest.exe src\Workbook.cs tests\WorkbookTest.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /platform:x64 /out:bin\tests\Dde64.exe src\DdeClient.cs tests\DdeTest.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /platform:x86 /out:bin\tests\Dde32.exe src\DdeClient.cs tests\DdeTest.cs
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /main:SakuraRss.BoardTest %APPEARANCE% /win32manifest:app.manifest /out:bin\tests\BoardTest.exe %APP% tests\BoardTest.cs
if errorlevel 1 exit /b 1
bin\tests\QuotesTest.exe || exit /b 1
bin\tests\WorkbookTest.exe || exit /b 1
bin\tests\Dde64.exe --peer bin\tests\Dde32.exe || exit /b 1
bin\tests\Dde32.exe --peer bin\tests\Dde64.exe || exit /b 1
bin\tests\BoardTest.exe || exit /b 1
bin\SakuraRssCli.exe demo || exit /b 1
echo All checks passed.
exit /b 0
