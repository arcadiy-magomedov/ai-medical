using System.Xml.Linq;
using AiMedical.Bot.Host;
using AiMedical.Cli;
using AiMedical.ClinicalEngine;
using AiMedical.Domain;
using AiMedical.Grounding;
using AiMedical.Harness;
using AiMedical.MiniApp.Relay;
using AiMedical.Storage;
using NetArchTest.Rules;
using Xunit;

namespace AiMedical.Architecture.Tests;

public sealed class LayerDependencyTests
{
    [Fact]
    public void Domain_Should_Have_No_Outer_Layer_Dependencies()
    {
        var result = Types.InAssembly(DomainAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.ClinicalEngine",
                "AiMedical.Grounding",
                "AiMedical.Storage",
                "AiMedical.Harness",
                "AiMedical.Bot.Host",
                "AiMedical.Cli",
                "Microsoft.Copilot",
                "Microsoft.Extensions.AI",
                "OpenAI",
                "Azure.AI",
                "Azure.Core",
                "Azure.Identity",
                "Microsoft.Data.Sqlite",
                "SQLitePCL",
                "System.CommandLine",
                "Telegram.Bot")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.Domain has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void ClinicalEngine_Must_Remain_Deterministic_And_LlmFree()
    {
        var result = Types.InAssembly(ClinicalEngineAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.Grounding",
                "AiMedical.Storage",
                "AiMedical.Harness",
                "AiMedical.Bot.Host",
                "AiMedical.Cli",
                "Microsoft.Copilot",
                "Microsoft.Extensions.AI",
                "OpenAI",
                "Azure.AI",
                "Azure.Core",
                "Azure.Identity",
                "Microsoft.Data.Sqlite",
                "SQLitePCL",
                "System.CommandLine",
                "Telegram.Bot",
                "System.Net.Http")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.ClinicalEngine has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Grounding_Should_Not_Depend_On_ClinicalEngine_Storage_Harness_Or_Hosts()
    {
        var result = Types.InAssembly(GroundingAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.ClinicalEngine",
                "AiMedical.Storage",
                "AiMedical.Harness",
                "AiMedical.Bot.Host",
                "AiMedical.Cli",
                "Microsoft.Copilot",
                "Azure.Core",
                "Azure.Identity",
                "Microsoft.Data.Sqlite",
                "SQLitePCL",
                "System.CommandLine",
                "Telegram.Bot")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.Grounding has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Storage_Should_Remain_Isolated_From_ClinicalEngine_Grounding_Harness_And_Hosts()
    {
        var result = Types.InAssembly(StorageAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.ClinicalEngine",
                "AiMedical.Grounding",
                "AiMedical.Harness",
                "AiMedical.Bot.Host",
                "AiMedical.Cli",
                "Microsoft.Copilot",
                "Azure.Core",
                "Azure.Identity",
                "System.CommandLine",
                "Telegram.Bot")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.Storage has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Harness_Should_Remain_Transport_And_Storage_Agnostic()
    {
        var result = Types.InAssembly(HarnessAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.Storage",
                "AiMedical.Bot.Host",
                "AiMedical.Cli",
                "Microsoft.Data.Sqlite",
                "SQLitePCL",
                "System.CommandLine",
                "Telegram.Bot")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.Harness has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void BotHost_Should_Not_Depend_On_Cli()
    {
        var result = Types.InAssembly(BotHostAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("AiMedical.Cli")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.Bot.Host has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Cli_Should_Not_Depend_On_BotHost_Harness_Grounding_Or_Chat_Sdks()
    {
        var result = Types.InAssembly(CliAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.Bot.Host",
                "AiMedical.Harness",
                "AiMedical.Grounding",
                "Microsoft.Copilot",
                "Telegram.Bot")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.Cli has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Relay_Should_Remain_Stateless_With_Zero_Vault_Bot_Or_Llm_Dependencies()
    {
        var result = Types.InAssembly(RelayAssemblyMarker.Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "AiMedical.ClinicalEngine",
                "AiMedical.Grounding",
                "AiMedical.Storage",
                "AiMedical.Harness",
                "AiMedical.Bot.Host",
                "AiMedical.Cli",
                "Microsoft.Copilot",
                "Microsoft.Data.Sqlite",
                "SQLitePCL",
                "Telegram.Bot")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"AiMedical.MiniApp.Relay has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    public static TheoryData<string, string[]> ForbiddenProjectReferences => new()
    {
        { "AiMedical.Domain", ["AiMedical.ClinicalEngine", "AiMedical.Grounding", "AiMedical.Storage", "AiMedical.Harness", "AiMedical.Bot.Host", "AiMedical.MiniApp.Relay", "AiMedical.Cli", "Microsoft.Copilot", "Azure.Core", "Azure.Identity", "Microsoft.Data.Sqlite", "System.CommandLine", "Telegram.Bot"] },
        { "AiMedical.ClinicalEngine", ["AiMedical.Grounding", "AiMedical.Storage", "AiMedical.Harness", "AiMedical.Bot.Host", "AiMedical.MiniApp.Relay", "AiMedical.Cli", "Microsoft.Copilot", "Microsoft.Extensions.AI", "OpenAI", "Azure.AI", "Azure.Core", "Azure.Identity", "Microsoft.Data.Sqlite", "System.CommandLine", "Telegram.Bot"] },
        { "AiMedical.Grounding", ["AiMedical.ClinicalEngine", "AiMedical.Storage", "AiMedical.Harness", "AiMedical.Bot.Host", "AiMedical.MiniApp.Relay", "AiMedical.Cli", "Microsoft.Copilot", "Azure.Core", "Azure.Identity", "Microsoft.Data.Sqlite", "System.CommandLine", "Telegram.Bot"] },
        { "AiMedical.Storage", ["AiMedical.ClinicalEngine", "AiMedical.Grounding", "AiMedical.Harness", "AiMedical.Bot.Host", "AiMedical.MiniApp.Relay", "AiMedical.Cli", "Microsoft.Copilot", "Azure.Core", "Azure.Identity", "System.CommandLine", "Telegram.Bot"] },
        { "AiMedical.Harness", ["AiMedical.Storage", "AiMedical.Bot.Host", "AiMedical.MiniApp.Relay", "AiMedical.Cli", "Microsoft.Data.Sqlite", "System.CommandLine", "Telegram.Bot"] },
        { "AiMedical.Bot.Host", ["AiMedical.Cli", "AiMedical.MiniApp.Relay"] },
        { "AiMedical.MiniApp.Relay", ["AiMedical.ClinicalEngine", "AiMedical.Grounding", "AiMedical.Storage", "AiMedical.Harness", "AiMedical.Bot.Host", "AiMedical.Cli", "Microsoft.Copilot", "Microsoft.Data.Sqlite", "SQLitePCLRaw", "Telegram.Bot"] },
        { "AiMedical.Cli", ["AiMedical.Bot.Host", "AiMedical.MiniApp.Relay", "AiMedical.Harness", "AiMedical.Grounding", "Microsoft.Copilot", "Telegram.Bot"] },
    };

    [Theory]
    [MemberData(nameof(ForbiddenProjectReferences))]
    public void Project_Files_Must_Conform_To_Canonical_Adr007_Dag(
        string projectName,
        string[] forbiddenTokens)
    {
        ArgumentNullException.ThrowIfNull(projectName);
        ArgumentNullException.ThrowIfNull(forbiddenTokens);

        AssertNoForbiddenDeclaredReferences(FindRepoRoot(), projectName, forbiddenTokens);
    }

    [Fact]
    public void Repository_Must_Enforce_Phi_Secret_And_SqlCipher_Guardrails()
    {
        var repoRoot = FindRepoRoot();
        var gitIgnore = File.ReadAllText(Path.Combine(repoRoot, ".gitignore"));
        var packagesProps = XDocument.Load(Path.Combine(repoRoot, "Directory.Packages.props"));
        var pinnedPackages = packagesProps
            .Descendants()
            .Where(element => string.Equals(element.Name.LocalName, "PackageVersion", StringComparison.Ordinal))
            .Select(element => element.Attribute("Include")?.Value)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("*.pdf", gitIgnore, StringComparison.Ordinal);
        Assert.Contains("*.db", gitIgnore, StringComparison.Ordinal);
        Assert.Contains(".env", gitIgnore, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(repoRoot, ".gitleaks.toml")));
        Assert.True(File.Exists(Path.Combine(repoRoot, ".githooks", "pre-commit")));
        Assert.True(File.Exists(Path.Combine(repoRoot, ".github", "workflows", "release.yml")));
        Assert.Contains("Azure.Core", pinnedPackages);
        Assert.Contains("Azure.Identity", pinnedPackages);
        Assert.Contains("Microsoft.Data.Sqlite.Core", pinnedPackages);
        Assert.Contains("SQLitePCLRaw.bundle_e_sqlcipher", pinnedPackages);
        Assert.Contains("System.CommandLine", pinnedPackages);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", pinnedPackages);
    }

    private static void AssertNoForbiddenDeclaredReferences(
        string repoRoot,
        string projectName,
        params string[] forbiddenTokens)
    {
        var projectFilePath = Path.Combine(repoRoot, "src", projectName, $"{projectName}.csproj");
        var references = ReadDeclaredReferences(projectFilePath);

        foreach (var token in forbiddenTokens)
        {
            Assert.DoesNotContain(
                references,
                reference =>
                    string.Equals(reference, token, StringComparison.OrdinalIgnoreCase) ||
                    reference.StartsWith($"{token}.", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string[] ReadDeclaredReferences(string projectFilePath)
    {
        var document = XDocument.Load(projectFilePath);
        return document
            .Descendants()
            .Where(element =>
                string.Equals(element.Name.LocalName, "ProjectReference", StringComparison.Ordinal) ||
                string.Equals(element.Name.LocalName, "PackageReference", StringComparison.Ordinal))
            .Select(element =>
            {
                var include = element.Attribute("Include")?.Value;
                if (string.IsNullOrWhiteSpace(include))
                {
                    return null;
                }

                return string.Equals(element.Name.LocalName, "ProjectReference", StringComparison.Ordinal)
                    ? Path.GetFileNameWithoutExtension(include.Replace('\\', '/'))
                    : include;
            })
            .OfType<string>()
            .ToArray();
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "AiMedical.slnx")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new InvalidOperationException("Could not locate repository root containing AiMedical.slnx.");
    }
}
