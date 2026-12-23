@echo off
rem 用本机的 .NET 11 SDK 执行 dotnet 命令（优先用 %LOCALAPPDATA%\Microsoft\dotnet11 下的 SDK，其次 PATH 里的 dotnet）。
rem 用法: tools\dnx.cmd build MyShell.slnx
set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet11\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"
"%DOTNET%" %*
