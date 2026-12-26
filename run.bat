dotnet run --project .\src\quick-image-viewer.csproj -r win-x64 -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:EnableMsixTooling=false -- %*
