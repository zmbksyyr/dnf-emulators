@echo off
cd /d "%~dp0"
dotnet build src\DNF115CN.Server\DNF115CN.Server.csproj -c Release
