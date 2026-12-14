@echo off
rem DinletKabuk.dll dosyasini uretir. Visual Studio 2022 Build Tools (C++) gerekir.
rem Yalnizca kabuk.cpp degisince calistirin; hazir DLL depoda durur.
setlocal
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath`) do set VS=%%i
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0"
cl /nologo /utf-8 /std:c++17 /O1 /MT /EHsc /W4 /WX /GS /guard:cf /DUNICODE /D_UNICODE /LD kabuk.cpp /Fo"%TEMP%\kabuk.obj" /Fe:DinletKabuk.dll /link /DEF:kabuk.def /IMPLIB:"%TEMP%\kabuk.lib" /guard:cf /DYNAMICBASE /NXCOMPAT advapi32.lib shlwapi.lib ole32.lib uuid.lib
