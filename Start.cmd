@echo off
setlocal
pushd "%~dp0" || exit /b 1
if exist Notebook.exe if exist data\build-1.6.1.ok goto run
set "compiler=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" goto missing
"%compiler%" /nologo /target:winexe /platform:anycpu /optimize+ /utf8output /out:Notebook.build.exe /reference:System.dll /reference:System.Core.dll /reference:System.Data.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.IO.Compression.dll src\Notebook.cs src\Library.cs src\Editor.cs src\Management.cs
if errorlevel 1 goto failed
move /y Notebook.build.exe Notebook.exe >nul
if errorlevel 1 goto failed
if not exist data mkdir data
type nul > data\build-1.6.1.ok
:run
start "" "%~dp0Notebook.exe"
popd
exit /b 0
:missing
echo Windows .NET Framework 4.x compiler was not found.
:failed
echo Build failed. Check the message above and folder write permission.
pause
popd
exit /b 1
