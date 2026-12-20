@echo off
rem See the notes at the end of this file. / Setsumei wa kono file no saigo.
chcp 65001 >nul
cd /d "%~dp0"
set PY=
if exist "%LOCALAPPDATA%\Programs\Python\Python313\python.exe" set PY="%LOCALAPPDATA%\Programs\Python\Python313\python.exe"
if not defined PY where py >nul 2>nul && set PY=py -3
if not defined PY where python >nul 2>nul && set PY=python
if not defined PY echo Python が見つかりません。https://www.python.org/downloads/ から入れてください。 & if "%NOPAUSE%"=="" pause
if not defined PY exit /b 1
echo Python: %PY%
%PY% -c "import tkinter" 2>nul || (echo この Python には tkinter がありません。python.org の Python を入れてください。 & if "%NOPAUSE%"=="" pause & exit /b 1)
%PY% -m PyInstaller --version >nul 2>nul || (echo PyInstaller が入っていません。次のコマンドで入れてから、もう一度実行してください: & echo   %PY% -m pip install pyinstaller & if "%NOPAUSE%"=="" pause & exit /b 1)
set "WORK=%TEMP%\HighlandSongModInstaller_build"
%PY% -m PyInstaller --noconfirm --clean --log-level WARN --distpath "%~dp0." --workpath "%WORK%" HighlandSongModInstaller.spec || (echo 作れませんでした。上の行を見てください。 & rmdir /s /q "%WORK%" 2>nul & if "%NOPAUSE%"=="" pause & exit /b 1)
rmdir /s /q "%WORK%" 2>nul
echo.
echo できました: %~dp0HighlandSongModInstaller.exe
if "%NOPAUSE%"=="" pause
exit /b 0

rem インストーラー／アンインストーラー（1 つの exe）を installer.py から作る
rem Build the installer / uninstaller (a single exe) from installer.py
rem （改行は CRLF。LF だと cmd が日本語の行を読み違える）
rem 要るもの / Needs: Python 3.8 以降（tkinter 込み。python.org の版なら入っている）、PyInstaller（py -3 -m pip install pyinstaller）
rem 出来上がり / Output: このフォルダの HighlandSongModInstaller.exe（配るときは mod.json と files フォルダと同じフォルダに入れる）
rem 途中のファイルは %TEMP%\HighlandSongModInstaller_build に作り、終わったら消す
