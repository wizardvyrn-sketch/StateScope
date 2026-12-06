@echo off
rem Installs Playwright's Firefox for web terminals with "browser: firefox" (Edge / Chrome use the installed browser).
rem Uses the Playwright driver bundled with the agent, so the browser build matches the agent's Playwright version.
rem Downloads about 100 MB from Playwright's CDN into %LOCALAPPDATA%\ms-playwright. Run it on each test PC that needs Firefox.
setlocal
set "PW=%~dp0..\bin\agent\.playwright"
if not exist "%PW%\package\cli.js" (
  echo not found: %PW%\package\cli.js ^(run this from the unpacked package^)
  exit /b 1
)
"%PW%\node\win32_x64\node.exe" "%PW%\package\cli.js" install firefox
exit /b %ERRORLEVEL%
