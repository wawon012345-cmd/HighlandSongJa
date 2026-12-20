@echo off
rem See the notes at the end of this file. / Setsumei wa kono file no saigo.
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "GAMEDIR="
set "PROF="
set "COPY="
:args
if "%~1"=="" goto args_done
if /i "%~1"=="prof" (set "PROF=1") else if /i "%~1"=="copy" (set "COPY=1") else (set "GAMEDIR=%~1")
shift
goto args
:args_done

where dotnet >nul 2>nul
if errorlevel 1 goto no_dotnet

if defined GAMEDIR goto have_game
for %%G in ("C:\Program Files (x86)\Steam\steamapps\common\A Highland Song" "C:\Program Files\Steam\steamapps\common\A Highland Song" "D:\SteamLibrary\steamapps\common\A Highland Song" "E:\SteamLibrary\steamapps\common\A Highland Song" "M:\SteamLibrary\steamapps\common\A Highland Song") do if not defined GAMEDIR if exist "%%~G\A Highland Song.exe" set "GAMEDIR=%%~G"
if not defined GAMEDIR goto no_game
:have_game
if not exist "%GAMEDIR%\A Highland Song.exe" goto no_game
echo ゲームのフォルダ: %GAMEDIR%

set "PROPS=-p:GameDir="%GAMEDIR%""
set "OUT=bin\Release"
if defined PROF set "OUT=bin\Prof"
if defined PROF echo 全機能版（開発版。処理ごとの時間を数える）をビルドします

echo.
echo [1/2] HighlandSongJa.dll
if defined PROF (dotnet build plugin\HighlandSongJa.csproj -c Release -nologo -v q %PROPS% -p:Prof=true) else (dotnet build plugin\HighlandSongJa.csproj -c Release -nologo -v q %PROPS%)
if errorlevel 1 goto failed
echo.
echo [2/2] HighlandSongLanguage.dll
dotnet build plugin_lang\HighlandSongLanguage.csproj -c Release -nologo -v q %PROPS%
if errorlevel 1 goto failed

echo.
echo できました:
echo   plugin\%OUT%\HighlandSongJa.dll
echo   plugin_lang\bin\Release\HighlandSongLanguage.dll
if not defined COPY goto done

echo.
echo ゲームへ写します
copy /y "plugin\%OUT%\HighlandSongJa.dll" "%GAMEDIR%\BepInEx\plugins\HighlandSongJa\HighlandSongJa.dll"
if errorlevel 1 goto copy_failed
copy /y "plugin_lang\bin\Release\HighlandSongLanguage.dll" "%GAMEDIR%\BepInEx\plugins\HighlandSongLanguage\HighlandSongLanguage.dll"
if errorlevel 1 goto copy_failed
echo 写しました。ゲームを起動し直すと効きます
goto done

:no_dotnet
echo.
echo dotnet が見つかりません。.NET SDK（6 以降）を入れてから、もう一度実行してください:
echo   https://dotnet.microsoft.com/download
goto fail_end
:no_game
echo.
echo ゲームのフォルダが見つかりません。A Highland Song.exe のあるフォルダを指定してください。例:
echo   build_plugin.bat "D:\SteamLibrary\steamapps\common\A Highland Song"
echo （Steam のライブラリでゲームを右クリック → 管理 → ローカルファイルを閲覧 で開くフォルダ）
goto fail_end
:copy_failed
echo.
echo ゲームへ写せませんでした。ゲームを終了してから、もう一度実行してください（ゲームが動いている間は dll を上書きできません）。
echo また、ゲームに一度この MOD を入れて、BepInEx\plugins\HighlandSongJa と HighlandSongLanguage のフォルダがあることを確かめてください。
goto fail_end
:failed
echo.
echo ビルドに失敗しました。上に出た「error」の行を見てください。
goto fail_end

:done
endlocal
if "%NOPAUSE%"=="" pause
exit /b 0
:fail_end
endlocal
if "%NOPAUSE%"=="" pause
exit /b 1

rem ============================================================
rem HighlandSongJa のプラグイン（HighlandSongJa.dll・HighlandSongLanguage.dll）をソースからビルドする
rem 誰でもソースからビルドできるように
rem
rem 使い方（このファイルをダブルクリックしてもよい）:
rem   build_plugin.bat                          … 配る版をビルド（ゲームのフォルダは自動で探す）
rem   build_plugin.bat "D:\SteamLibrary\steamapps\common\A Highland Song"   … ゲームのフォルダを指定
rem   build_plugin.bat prof                     … 全機能版（処理ごとの時間を数える開発版。bin\Prof に出す）
rem   build_plugin.bat copy                     … ビルドしたあと、ゲームの BepInEx\plugins へ写す
rem   （prof・copy・ゲームのフォルダは、いくつ並べてもよい）
rem
rem 要るもの:
rem   .NET SDK 6 以降（dotnet コマンド）  https://dotnet.microsoft.com/download
rem   ゲーム（Steam 版）に BepInEx 5（x64）と XUnity.AutoTranslator を入れて、一度起動したもの
rem   ゲームの dll はソースに含めない。ビルドする PC のゲームのフォルダから参照するだけ
rem   初めてのビルドでは、.NET Framework 4.7.2 の参照用の部品をインターネットから自動で取る（2 回目からは要らない）
rem ============================================================
