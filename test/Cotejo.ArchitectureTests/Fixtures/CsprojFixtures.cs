namespace Cotejo.ArchitectureTests.Fixtures;

/// <summary>MSBuild files with deliberate violations, used to prove the rules fail.</summary>
internal static class CsprojFixtures
{
    public const string DomainReferencingData = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="..\Cotejo.Data\Cotejo.Data.csproj" />
          </ItemGroup>
        </Project>
        """;

    public const string ApplicationReferencingEfCore = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <PackageReference Include="Mediator.Abstractions" />
            <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" />
          </ItemGroup>
          <ItemGroup>
            <ProjectReference Include="..\Cotejo.Domain\Cotejo.Domain.csproj" />
          </ItemGroup>
        </Project>
        """;

    public const string DirectoryBuildPropsInjectingPackage = """
        <Project>
          <ItemGroup>
            <PackageReference Include="Npgsql" />
          </ItemGroup>
        </Project>
        """;

    public const string DirectoryPackagesPropsWithGlobalPackage = """
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Npgsql" Version="10.0.4" />
            <GlobalPackageReference Include="StackExchange.Redis" Version="2.13.17" />
          </ItemGroup>
        </Project>
        """;

    public const string RestoreGraphWithTransitiveNpgsql = """
        {
          "version": 3,
          "libraries": {
            "Mediator.Abstractions/3.0.2": { "type": "package" },
            "Npgsql/10.0.4": { "type": "package" },
            "Cotejo.Domain/1.0.0": { "type": "project" }
          }
        }
        """;
}
