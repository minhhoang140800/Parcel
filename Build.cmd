@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (echo Windows .NET Framework 4.x compiler not found.& pause & exit /b 1)
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:Parcel.ico /out:Parcel.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll /r:System.Security.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Management.dll /r:lib\Microsoft.Web.WebView2.Core.dll /r:lib\Microsoft.Web.WebView2.WinForms.dll /resource:ui.html,ui.html /resource:lib\Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll /resource:lib\Microsoft.Web.WebView2.WinForms.dll,Microsoft.Web.WebView2.WinForms.dll /resource:lib\WebView2Loader.dll,WebView2Loader.dll Parcel.cs Setup.cs Updater.cs Profiles.cs WebUi.cs Peer.cs
if errorlevel 1 (pause & exit /b 1)
start "" "%~dp0Parcel.exe"
