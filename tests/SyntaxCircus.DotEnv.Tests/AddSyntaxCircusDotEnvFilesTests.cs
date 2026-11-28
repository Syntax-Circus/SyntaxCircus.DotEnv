using Microsoft.AspNetCore.Builder;
using SyntaxCircus.DotEnv.Tests.Infrastructure;

namespace SyntaxCircus.DotEnv.Tests;

// These tests write real .env files to a per-test temp directory and load them for real via
// DotNetEnv. AddSyntaxCircusDotEnvFiles only ever writes into the given IConfigurationBuilder —
// it never touches the real process environment. A test that sets a process variable itself must
// clear it in a finally block.
// Shares a collection with UserSecretsPrecedenceTests: Development hosts built here load the test
// assembly's user-secrets folder, which those tests create and delete.
[Collection("UserSecretsFolder")]
public sealed class AddSyntaxCircusDotEnvFilesTests : IDisposable
{
    private readonly TempDirectory _tempDirectory = new();

    public void Dispose() => _tempDirectory.Dispose();

    private static string UniqueKey(string suffix) => $"SC_TEST_{Guid.NewGuid():N}_{suffix}";

    [Fact]
    public void NullBuilder_ThrowsArgumentNullException()
    {
        Should.Throw<ArgumentNullException>(() =>
            DotEnvConfigurationExtensions.AddSyntaxCircusDotEnvFiles(null!, _tempDirectory.Path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankBasePath_ThrowsArgumentException(string basePath)
    {
        var builder = new ConfigurationBuilder();

        Should.Throw<ArgumentException>(() => builder.AddSyntaxCircusDotEnvFiles(basePath));
    }

    [Fact]
    public void NoFilesPresent_NoSourcesAdded()
    {
        var builder = new ConfigurationBuilder();
        var countBefore = builder.Sources.Count;

        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Sources.Count.ShouldBe(countBefore);
    }

    [Fact]
    public void OnlyDotEnv_ValueApplied()
    {
        var key = UniqueKey("ONLY_ENV");
        _tempDirectory.WriteFile(".env", $"{key}=from-env\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);
        var configuration = builder.Build();

        configuration[key].ShouldBe("from-env");
    }

    [Fact]
    public void OnlyDotEnvLocal_ValueApplied()
    {
        var key = UniqueKey("ONLY_LOCAL");
        _tempDirectory.WriteFile(".env.local", $"{key}=from-local\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);
        var configuration = builder.Build();

        configuration[key].ShouldBe("from-local");
    }

    [Fact]
    public void BothFiles_LocalWinsOverEnv()
    {
        var key = UniqueKey("BOTH");
        _tempDirectory.WriteFile(".env", $"{key}=from-env\n");
        _tempDirectory.WriteFile(".env.local", $"{key}=from-local\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);
        var configuration = builder.Build();

        configuration[key].ShouldBe("from-local");
    }

    [Fact]
    public void DoubleUnderscore_MapsToConfigurationPathDelimiter()
    {
        var prefix = UniqueKey("SECTION");
        _tempDirectory.WriteFile(".env", $"{prefix}__Child=nested-value\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);
        var configuration = builder.Build();

        configuration[$"{prefix}:Child"].ShouldBe("nested-value");
    }

    [Fact]
    public void NoHostPrefix_AllKeysTreatedAsGeneric()
    {
        var key = UniqueKey("GENERIC");
        _tempDirectory.WriteFile(".env", $"{key}=generic-value\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path, hostPrefix: null);
        var configuration = builder.Build();

        configuration[key].ShouldBe("generic-value");
    }

    [Fact]
    public void HostPrefix_MatchingKey_PrefixStrippedAndApplied()
    {
        var suffix = UniqueKey("HOSTKEY");
        var hostPrefix = "ApiHost__";
        _tempDirectory.WriteFile(".env", $"{hostPrefix}{suffix}=host-specific-value\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path, hostPrefix);
        var configuration = builder.Build();

        configuration[suffix].ShouldBe("host-specific-value");
    }

    [Fact]
    public void HostPrefix_KeyMatchingDifferentKnownPrefix_Excluded()
    {
        var suffix = UniqueKey("OTHERHOST");
        var otherHostPrefix = "WebHost__";
        var thisHostPrefix = "ApiHost__";
        _tempDirectory.WriteFile(".env", $"{otherHostPrefix}{suffix}=should-not-apply\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path, thisHostPrefix, [thisHostPrefix, otherHostPrefix]);
        var configuration = builder.Build();

        configuration[suffix].ShouldBeNull();
        configuration[$"{otherHostPrefix}{suffix}"].ShouldBeNull();
    }

    [Fact]
    public void KeyMatchingNoKnownPrefix_AlwaysAppliedAsGeneric()
    {
        var key = UniqueKey("UNPREFIXED");
        _tempDirectory.WriteFile(".env", $"{key}=always-applies\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path, "ApiHost__", ["ApiHost__", "WebHost__"]);
        var configuration = builder.Build();

        configuration[key].ShouldBe("always-applies");
    }

    [Fact]
    public void DotEnvSources_InsertedBeforeEnvironmentVariablesSource()
    {
        var key = UniqueKey("ORDER");
        _tempDirectory.WriteFile(".env", $"{key}=dotenv-value\n");

        var builder = new ConfigurationBuilder();
        builder.AddEnvironmentVariables();

        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        var memorySourceIndex = builder.Sources
            .Select((source, index) => (source, index))
            .First(x => x.source is Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource)
            .index;
        var environmentSourceIndex = builder.Sources
            .Select((source, index) => (source, index))
            .First(x => x.source.GetType().Name == "EnvironmentVariablesConfigurationSource")
            .index;

        memorySourceIndex.ShouldBeLessThan(environmentSourceIndex);
    }

    [Fact]
    public void MultipleEnvironmentVariablesSources_DotEnvInsertedAfterLastOne()
    {
        // Shaped like WebApplicationBuilder.Configuration.Sources: an early
        // EnvironmentVariablesConfigurationSource added by host bootstrap, then an
        // appsettings.json-equivalent source, then the "real" EnvironmentVariablesConfigurationSource
        // that's meant to win over appsettings.json. Dotenv should be inserted right before the
        // *last* one, so it overrides the appsettings-equivalent source but still loses to real
        // process env vars.
        var key = UniqueKey("MULTIENV");
        _tempDirectory.WriteFile(".env.local", $"{key}=from-dotenv\n");

        var builder = new ConfigurationBuilder();
        builder.AddEnvironmentVariables();
        builder.AddInMemoryCollection(new Dictionary<string, string?> { [key] = "from-appsettings" });
        builder.AddEnvironmentVariables();

        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);
        var configuration = builder.Build();

        configuration[key].ShouldBe("from-dotenv");
    }

    [Fact]
    public void WebApplicationBuilder_DotEnvOverridesAppSettingsJson()
    {
        var key = UniqueKey("WEBAPP");
        _tempDirectory.WriteFile("appsettings.json", $$"""{"{{key}}": "from-appsettings"}""");
        _tempDirectory.WriteFile(".env.local", $"{key}=from-dotenv\n");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = _tempDirectory.Path,
            EnvironmentName = "Development",
        });

        builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Configuration[key].ShouldBe("from-dotenv");
    }

    [Theory]
    [InlineData("web")]
    [InlineData("slim")]
    [InlineData("generic")]
    public void SourcesAddedBeforeCall_EnvironmentAndCommandLineStillBeatDotEnv(string host)
    {
        var envKey = UniqueKey("REAL_ENV");
        var argKey = UniqueKey("ARG");
        var jsonKey = UniqueKey("ADDED_JSON");
        var memoryKey = UniqueKey("ADDED_MEMORY");
        var settingsKey = UniqueKey("SETTINGS");
        _tempDirectory.WriteFile("appsettings.json", $$"""{"{{settingsKey}}": "from-appsettings"}""");
        _tempDirectory.WriteFile("extra.json", $$"""{"{{jsonKey}}": "from-added-json"}""");
        _tempDirectory.WriteFile(
            ".env",
            $"{envKey}=from-dotenv\n{argKey}=from-dotenv\n{jsonKey}=from-dotenv\n{memoryKey}=from-dotenv\n{settingsKey}=from-dotenv\n");

        Environment.SetEnvironmentVariable(envKey, "from-environment");
        try
        {
            var builder = CreateHostBuilder(host, [$"--{argKey}=from-command-line"]);
            builder.Configuration.AddJsonFile(Path.Combine(_tempDirectory.Path, "extra.json"));
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { [memoryKey] = "from-added-memory" });

            builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

            builder.Configuration[envKey].ShouldBe("from-environment");
            builder.Configuration[argKey].ShouldBe("from-command-line");
            builder.Configuration[jsonKey].ShouldBe("from-added-json");
            builder.Configuration[memoryKey].ShouldBe("from-added-memory");
            builder.Configuration[settingsKey].ShouldBe("from-dotenv");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, null);
        }
    }

    [Fact]
    public void ProjectOnlyMethod_SourceAddedBeforeCall_CommandLineStillBeatsDotEnv()
    {
        var argKey = UniqueKey("PROJECT_ARG");
        _tempDirectory.WriteFile(".env", $"{argKey}=from-dotenv\n");
        var builder = CreateHostBuilder("web", [$"--{argKey}=from-command-line"]);
        builder.Configuration.AddInMemoryCollection();

        builder.Configuration.AddSyntaxCircusProjectDotEnvFiles(_tempDirectory.Path);

        builder.Configuration[argKey].ShouldBe("from-command-line");
    }

    [Fact]
    public void UnprefixedEnvironmentSourceBeforeAppSettings_DotEnvStillOverridesAppSettings()
    {
        // A real host shape: when the caller hands the host configuration that already reads
        // environment variables, an unprefixed source sits BEFORE appsettings.json. Azure Functions
        // isolated builds a similar list. Dotenv must still beat appsettings.json.
        var settingsKey = UniqueKey("PREPOPULATED_SETTINGS");
        _tempDirectory.WriteFile("appsettings.json", $$"""{"{{settingsKey}}": "from-appsettings"}""");
        _tempDirectory.WriteFile(".env", $"{settingsKey}=from-dotenv\n");
        var seeded = new ConfigurationManager();
        seeded.AddEnvironmentVariables();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Configuration = seeded,
            ContentRootPath = _tempDirectory.Path,
            EnvironmentName = "Development",
        });
        builder.Configuration[settingsKey].ShouldBe("from-appsettings");

        builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Configuration[settingsKey].ShouldBe("from-dotenv");
    }

    [Fact]
    public void SourceAddedAfterUnprefixedEnvironmentVariables_OverridesDotEnv()
    {
        // Documented behaviour: with no environment or command-line source after the last added
        // source, dotenv goes before the first unprefixed environment source, below that addition.
        var key = UniqueKey("AFTERENV");
        _tempDirectory.WriteFile(".env", $"{key}=from-dotenv\n");

        var builder = new ConfigurationBuilder();
        builder.AddEnvironmentVariables();
        builder.AddInMemoryCollection(new Dictionary<string, string?> { [key] = "added-later" });

        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Build()[key].ShouldBe("added-later");
    }

    [Fact]
    public void SourceThenEnvironmentVariablesAddedBeforeCall_DotEnvStillBeatsCommandLine_KnownLimitation()
    {
        // Pins the limitation stated in the README. The source list looks the same as the real
        // host shape above, so the method can't tell them apart.
        var argKey = UniqueKey("LIMITATION_ARG");
        _tempDirectory.WriteFile(".env", $"{argKey}=from-dotenv\n");
        var builder = CreateHostBuilder("web", [$"--{argKey}=from-command-line"]);
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration.AddEnvironmentVariables();

        builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Configuration[argKey].ShouldBe("from-dotenv");
    }

    [Fact]
    public void PreFilledHost_SourceAddedBeforeCall_DotEnvStillOverridesAppSettings()
    {
        var settingsKey = UniqueKey("PREFILLED_ADDED_SETTINGS");
        var envKey = UniqueKey("PREFILLED_ADDED_ENV");
        _tempDirectory.WriteFile("appsettings.json", $$"""{"{{settingsKey}}": "from-appsettings"}""");
        _tempDirectory.WriteFile(".env", $"{settingsKey}=from-dotenv\n{envKey}=from-dotenv\n");
        Environment.SetEnvironmentVariable(envKey, "from-environment");
        try
        {
            var seeded = new ConfigurationManager();
            seeded.AddEnvironmentVariables();
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                Configuration = seeded,
                ContentRootPath = _tempDirectory.Path,
                EnvironmentName = "Development",
            });
            builder.Configuration.AddInMemoryCollection();

            builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

            builder.Configuration[settingsKey].ShouldBe("from-dotenv");
            builder.Configuration[envKey].ShouldBe("from-environment");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, null);
        }
    }

    [Fact]
    public void RepeatedAppSettings_SourceAddedBeforeCall_DotEnvOverridesTheLastCopy()
    {
        // Shaped like Azure Functions isolated, which repeats appsettings.json with an unprefixed
        // environment source between the two copies.
        var key = UniqueKey("REPEATED_SETTINGS");
        _tempDirectory.WriteFile("appsettings.json", $$"""{"{{key}}": "from-appsettings"}""");
        _tempDirectory.WriteFile(".env", $"{key}=from-dotenv\n");
        var builder = new ConfigurationBuilder();
        builder.SetBasePath(_tempDirectory.Path);
        builder.AddEnvironmentVariables("DOTNET_");
        builder.AddJsonFile("appsettings.json");
        builder.AddEnvironmentVariables();
        builder.AddJsonFile("appsettings.json");
        builder.AddEnvironmentVariables();
        builder.AddInMemoryCollection();

        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Build()[key].ShouldBe("from-dotenv");
    }

    [Theory]
    [InlineData("command-line")]
    [InlineData("prefixed-environment")]
    public void SourceThenCommandLineOrPrefixedEnvironmentAddedBeforeCall_DotEnvBeatsRealEnvironment_KnownLimitation(string added)
    {
        // Pins the second limitation stated in the README (unchanged from 0.1.5).
        var envKey = UniqueKey("LIMITATION_ENV");
        _tempDirectory.WriteFile(".env", $"{envKey}=from-dotenv\n");
        Environment.SetEnvironmentVariable(envKey, "from-environment");
        try
        {
            var builder = CreateHostBuilder("web", []);
            builder.Configuration.AddInMemoryCollection();
            if (added == "command-line")
            {
                builder.Configuration.AddCommandLine([]);
            }
            else
            {
                builder.Configuration.AddEnvironmentVariables("SC_TEST_PREFIX_");
            }

            builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

            builder.Configuration[envKey].ShouldBe("from-dotenv");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, null);
        }
    }

    [Fact]
    public void PreFilledHost_AnotherAppSettingsJsonAddedBeforeCall_DotEnvStillOverridesHostAppSettings()
    {
        var settingsKey = UniqueKey("SECOND_APPSETTINGS");
        _tempDirectory.WriteFile("appsettings.json", $$"""{"{{settingsKey}}": "from-appsettings"}""");
        _tempDirectory.WriteFile("shared/appsettings.json", "{}");
        _tempDirectory.WriteFile(".env", $"{settingsKey}=from-dotenv\n");
        var seeded = new ConfigurationManager();
        seeded.AddEnvironmentVariables();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Configuration = seeded,
            ContentRootPath = _tempDirectory.Path,
            EnvironmentName = "Development",
        });
        builder.Configuration.AddJsonFile(Path.Combine(_tempDirectory.Path, "shared", "appsettings.json"));

        builder.Configuration.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);

        builder.Configuration[settingsKey].ShouldBe("from-dotenv");
    }

    private IHostApplicationBuilder CreateHostBuilder(string host, string[] args) => host switch
    {
        "web" => WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = _tempDirectory.Path,
            EnvironmentName = "Development",
        }),
        "slim" => WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = _tempDirectory.Path,
            EnvironmentName = "Development",
        }),
        _ => Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = _tempDirectory.Path,
            EnvironmentName = "Development",
        }),
    };

    [Fact]
    public void CalledMultipleTimes_DoesNotMutateRealProcessEnvironment()
    {
        var keyA = UniqueKey("NOMUTATE_A");
        var keyB = UniqueKey("NOMUTATE_B");
        using var otherTempDirectory = new TempDirectory();
        _tempDirectory.WriteFile(".env", $"{keyA}=value-a\n");
        otherTempDirectory.WriteFile(".env", $"{keyB}=value-b\n");

        var builder = new ConfigurationBuilder();
        builder.AddSyntaxCircusDotEnvFiles(_tempDirectory.Path);
        builder.AddSyntaxCircusDotEnvFiles(otherTempDirectory.Path);

        Environment.GetEnvironmentVariable(keyA).ShouldBeNull();
        Environment.GetEnvironmentVariable(keyB).ShouldBeNull();
    }
}
