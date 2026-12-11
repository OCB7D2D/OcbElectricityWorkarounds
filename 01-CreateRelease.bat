@echo off

SET NAME=OcbElectricityWorkarounds

if not exist build\ (
  mkdir build
)

if exist build\%NAME%\ (
  echo remove existing directory
  rmdir build\%NAME% /S /Q
)

mkdir build\%NAME%

SET VERSION=snapshot

if not "%1"=="" (
  SET VERSION=%1
)

echo create %VERSION%

xcopy *.xml build\%NAME%\
xcopy *.md build\%NAME%\
xcopy *.dll build\%NAME%\

cd build
echo Packaging %NAME%-%VERSION%-V3.4.zip
powershell Compress-Archive %NAME% %NAME%-%VERSION%-V3.4.zip -Force
SET RV=%ERRORLEVEL%
cd ..

if not defined CI pause
exit /B %RV%
