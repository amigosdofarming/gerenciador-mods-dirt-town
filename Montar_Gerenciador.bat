@echo off
title Montar o Gerenciador de Mods do Dirt Town - Amigos do Farming
cd /d "%~dp0"
echo.
echo  === Montar o Gerenciador de Mods do Dirt Town ===
echo  Usa o compilador que ja vem no Windows. Nao instala nada e nao mexe no jogo.
echo.
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "ICONE="
if exist "icone.ico" set "ICONE=/win32icon:icone.ico"
if not exist "Gerenciador_Mods_Dirt_Town.cs" echo  Falta o arquivo Gerenciador_Mods_Dirt_Town.cs nesta pasta.
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 %ICONE% /out:Gerenciador_Mods_Dirt_Town.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll Gerenciador_Mods_Dirt_Town.cs
if errorlevel 1 echo. & echo  Deu erro ao montar. Tire uma foto desta janela.
if not errorlevel 1 echo. & echo  Pronto: Gerenciador_Mods_Dirt_Town.exe foi criado nesta pasta.
echo.
pause
