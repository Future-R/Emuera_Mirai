dotnet publish Emuera\Emuera.csproj -c Release-NAudio -r win-x64 -o Emuera\artifacts\publish\singlecheck
pause
start "" .\Emuera\artifacts\publish\singlecheck