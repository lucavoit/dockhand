@echo off
rem Starts the AI usage helper in the background (no window). Put a shortcut to this
rem file in shell:startup (Win+R) to launch it at login. Output goes to helper.log.
where node >nul 2>&1 || (echo Node.js not found. Install it from https://nodejs.org & pause & exit /b 1)
powershell -NoProfile -WindowStyle Hidden -Command "Start-Process -WindowStyle Hidden -FilePath cmd.exe -ArgumentList '/c','node \"%~dp0usage-server.js\" >> \"%~dp0helper.log\" 2>&1'"
