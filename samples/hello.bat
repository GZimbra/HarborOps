@echo off
rem Script de exemplo para o ScriptDock (cmd).
echo Iniciando em %DATE% %TIME%
echo Argumento 1: %~1
ping -n 3 127.0.0.1 >nul
echo Concluido.
exit /b 0
