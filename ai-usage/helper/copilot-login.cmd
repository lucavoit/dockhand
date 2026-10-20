@echo off
rem One-time GitHub sign-in so the helper can read your Copilot quota.
where node >nul 2>&1 || (echo Node.js not found. Install it from https://nodejs.org & pause & exit /b 1)
node "%~dp0usage-server.js" --login-copilot
pause
