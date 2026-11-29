# Dependency licenses and notices

The release copies .NET runtime notices from the resolved runtime pack and
copies notice files supplied with the restored runtime dependencies into
`licenses/nuget/`. The files kept here come from the following upstream sources.

- Garnet 2.1.5 ([source](https://github.com/microsoft/garnet/tree/v2.1.5))
- BfTree 0.5.4, used by Garnet’s native BfTree library ([crate](https://crates.io/crates/bf-tree/0.5.4))
- DiskANN Garnet 4.0.4 ([source](https://github.com/microsoft/DiskANN/tree/diskann-garnet-v4.0.4))
- Lua 5.4.8, bundled by KeraLua 1.4.9 ([license in lua.h](https://github.com/Lua/lua/blob/v5.4.8/lua.h))
- Azure SDK for .NET ([source](https://github.com/Azure/azure-sdk-for-net/tree/724366b17b92e657d2136d470077c769e89818c7))
- Microsoft Authentication Library 4.76.0 ([source](https://github.com/AzureAD/microsoft-authentication-library-for-dotnet/tree/c21e39b9e83f38834c9f6e31947b3ccb5290ea90))
- Microsoft IdentityModel 8.17.0 ([source](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/tree/7b061d4d34b0c0b5f8d4efcfadc3e2659fcddc49))
