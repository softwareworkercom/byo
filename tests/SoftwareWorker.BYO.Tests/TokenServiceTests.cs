using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Globalization;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class TokenServiceTests : IDisposable
{
    private readonly string _originalSettingsFilePath;
    private readonly string _originalSettingsSecretsFilePath;
    private readonly string _originalSecretsFilePath;
    private readonly string _originalSecretsSettingsFilePath;
    private readonly string _originalFilesFilePath;
    private readonly string _originalFileTokenDirectoryPath;
    private readonly string _testStorageDirectory;

    public TokenServiceTests()
    {
        _originalSettingsFilePath = SettingsService.SettingsFilePath;
        _originalSettingsSecretsFilePath = SettingsService.SecretsFilePath;
        _originalSecretsFilePath = SecretsService.SecretsFilePath;
        _originalSecretsSettingsFilePath = SecretsService.SettingsFilePath;
        _originalFilesFilePath = FilesService.FilesFilePath;
        _originalFileTokenDirectoryPath = TokenService.FileTokenDirectoryPath;

        _testStorageDirectory = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testStorageDirectory);

        var settingsFilePath = Path.Combine(_testStorageDirectory, "settings.json");
        var secretsFilePath = Path.Combine(_testStorageDirectory, "secrets.json");

        SettingsService.SettingsFilePath = settingsFilePath;
        SettingsService.SecretsFilePath = secretsFilePath;
        SecretsService.SettingsFilePath = settingsFilePath;
        SecretsService.SecretsFilePath = secretsFilePath;
        FilesService.FilesFilePath = Path.Combine(_testStorageDirectory, "files.json");
        TokenService.FileTokenDirectoryPath = _testStorageDirectory;
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceTokensFromOverrides_CaseInsensitive()
    {
        const string text = "Hello {{Tests.TokenA}} and {{tests.tokena}}";
        var overrides = new Dictionary<string, string>
        {
            ["TESTS.TOKENA"] = "world"
        };

        var result = TokenService.ResolveTokens(text, tokenOverrides: overrides);

        Assert.Equal("Hello world and world", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceNestedObjectPropertyTokens()
    {
        const string text = "Repository: {{Project.Repository.Name}}";
        var model = new
        {
            Project = new
            {
                Repository = new
                {
                    Name = "byo"
                }
            }
        };

        var result = TokenService.ResolveTokens(text, model);

        Assert.Equal("Repository: byo", result);
    }

    [Fact]
    public void ResolveTokens_ShouldPrioritizeOverridesOverObjectValues()
    {
        const string text = "Repository: {{Project.Repository.Name}}";
        var model = new
        {
            Project = new
            {
                Repository = new
                {
                    Name = "from-object"
                }
            }
        };
        var overrides = new Dictionary<string, string>
        {
            ["Project.Repository.Name"] = "from-override"
        };

        var result = TokenService.ResolveTokens(text, model, overrides);

        Assert.Equal("Repository: from-override", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceTokenWithClassPrefixUsingObjectTraversal()
    {
        const string text = "Repository: {{Model.Project.Repository.Name}}";
        var model = new
        {
            Project = new
            {
                Repository = new
                {
                    Name = "byo"
                }
            }
        };

        var result = TokenService.ResolveTokens(text, model);

        Assert.Equal("Repository: byo", result);
    }

    [Fact]
    public void ResolveTokens_ShouldNotResolveSingleSegmentTokenFromObject()
    {
        const string text = "Repository: {{Name}}";
        var model = new { Name = "byo" };

        var result = TokenService.ResolveTokens(text, model);

        Assert.Equal("Repository: ", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveNestedJsonElementProperties()
    {
        const string text = "Name={{project.repository.name}}, Id={{project.id}}, Enabled={{project.enabled}}";
        using var json = JsonDocument.Parse("""
            {
              "project": {
                "repository": { "name": "byo" },
                "id": 42,
                "enabled": true
              }
            }
            """);

        var result = TokenService.ResolveTokens(text, json.RootElement);

        Assert.Equal("Name=byo, Id=42, Enabled=true", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveSingleSegmentJsonElementProperty()
    {
        const string text = "Name={{Name}}";
        using var json = JsonDocument.Parse("""
            {
              "Name": "byo"
            }
            """);

        var result = TokenService.ResolveTokens(text, json.RootElement);

        Assert.Equal("Name=byo", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceJsonElementNullValueWithEmptyString()
    {
        const string text = "Description={{project.description}}";
        using var json = JsonDocument.Parse("""
            {
              "project": {
                "description": null
              }
            }
            """);

        var result = TokenService.ResolveTokens(text, json.RootElement);

        Assert.Equal("Description=", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceGuidToken()
    {
        const string text = "Correlation={{Guid}}";

        var result = TokenService.ResolveTokens(text);

        Assert.StartsWith("Correlation=", result, StringComparison.Ordinal);
        Assert.DoesNotContain("{{Guid}}", result, StringComparison.Ordinal);
        var guidValue = result["Correlation=".Length..];
        Assert.Matches("^[0-9a-fA-F-]{36}$", guidValue);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceCurrentDateAndTimeSystemTokens()
    {
        var beforeLocal = DateTime.Now;
        var beforeUtc = DateTime.UtcNow;

        var result = TokenService.ResolveTokens("LocalDate={{DateNow}}; LocalDateTime={{DateTimeNow}}; UtcDate={{UtcDateNow}}; UtcDateTime={{UtcDateTimeNow}}");

        var afterLocal = DateTime.Now;
        var afterUtc = DateTime.UtcNow;
        var parts = result.Split("; ", StringSplitOptions.None)
            .Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => part[1], StringComparer.Ordinal);

        var localDate = DateTime.ParseExact(parts["LocalDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var localDateTime = DateTime.ParseExact(parts["LocalDateTime"], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var utcDate = DateTime.ParseExact(parts["UtcDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var utcDateTime = DateTime.ParseExact(parts["UtcDateTime"], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        Assert.Contains(localDate.Date, new[] { beforeLocal.Date, afterLocal.Date });
        Assert.InRange(localDateTime, beforeLocal.AddMinutes(-1), afterLocal.AddMinutes(1));
        Assert.Contains(utcDate.Date, new[] { beforeUtc.Date, afterUtc.Date });
        Assert.InRange(utcDateTime, beforeUtc.AddMinutes(-1), afterUtc.AddMinutes(1));
    }

    [Fact]
    public void ResolveTokens_ShouldSupportColonTokensFromOverrides()
    {
        const string text = "Tenant={{context:tenant}}";
        var overrides = new Dictionary<string, string>
        {
            ["context:tenant"] = "prod"
        };

        var result = TokenService.ResolveTokens(text, tokenOverrides: overrides);

        Assert.Equal("Tenant=prod", result);
    }

    [Fact]
    public void ParseOverridesFromCommandLine_ShouldSupportSpaceSeparatedValues()
    {
        var overrides = TokenService.ParseOverridesFromCommandLine(new[]
        {
            "byo.dll",
            "--Tenant", "prod",
            "--context:region", "westus",
            "--async"
        });

        Assert.Equal("prod", overrides["Tenant"]);
        Assert.Equal("westus", overrides["context:region"]);
        Assert.False(overrides.ContainsKey("connection"));
        Assert.False(overrides.ContainsKey("async"));
    }

    [Fact]
    public void ParseOverridesFromCommandLine_ShouldIgnoreEqualsSeparatedValues()
    {
        var overrides = TokenService.ParseOverridesFromCommandLine(new[]
        {
            "byo.dll",
            "--Tenant=prod",
            "--context:region=westus"
        });

        Assert.Empty(overrides);
    }

    [Fact]
    public void ParseOverridesFromCommandLine_ShouldIgnoreFlagsAndMissingValues()
    {
        var overrides = TokenService.ParseOverridesFromCommandLine(new[]
        {
            "byo.dll",
            "--flag-only",
            "--missing-value",
            "--next-option",
            "--Tenant",
            "prod"
        });

        Assert.Single(overrides);
        Assert.Equal("prod", overrides["Tenant"]);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceUnresolvedTokensWithEmptyString()
    {
        const string text = "Value: {{TokenServiceTests_Unresolved_987654321}}";

        var result = TokenService.ResolveTokens(text);

        Assert.Equal("Value: ", result);
    }

    [Fact]
    public void ResolveTokens_ShouldLeaveTextUnchangedWhenNoTokensExist()
    {
        const string text = "No placeholders here";

        var result = TokenService.ResolveTokens(text);

        Assert.Equal(text, result);
    }

    [Fact]
    public void ResolveTokens_ShouldConvertDateTimeWindowOverridesToAbsoluteDateTime()
    {
        var before = DateTime.Now.AddDays(-7);

        var result = TokenService.ResolveTokens("From={{DateTimeWindow}}", tokenOverrides: new Dictionary<string, string>
        {
            ["DateTimeWindow"] = "7d"
        });

        var after = DateTime.Now.AddDays(-7);
        var value = result["From=".Length..];
        var parsed = DateTime.ParseExact(value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        Assert.InRange(parsed, before.AddMinutes(-1), after.AddMinutes(1));
    }

    [Fact]
    public void ResolveTokens_ShouldConvertUtcDateTimeWindowOverridesToAbsoluteUtcDateTime()
    {
        var before = DateTime.UtcNow.AddDays(-7);

        var result = TokenService.ResolveTokens("From={{UtcDateTimeWindow}}", tokenOverrides: new Dictionary<string, string>
        {
            ["UtcDateTimeWindow"] = "7d"
        });

        var after = DateTime.UtcNow.AddDays(-7);
        var value = result["From=".Length..];
        var parsed = DateTime.ParseExact(value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        Assert.InRange(parsed, before.AddMinutes(-1), after.AddMinutes(1));
    }

    [Fact]
    public void ResolveTokens_ShouldConvertDateTimeWindowOverridesCaseInsensitively()
    {
        var before = DateTime.Now.AddDays(-7);

        var result = TokenService.ResolveTokens("From={{datetimewindow}}", tokenOverrides: new Dictionary<string, string>
        {
            ["DATETIMEWINDOW"] = " 7 D "
        });

        var after = DateTime.Now.AddDays(-7);
        var value = result["From=".Length..];
        var parsed = DateTime.ParseExact(value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        Assert.InRange(parsed, before.AddMinutes(-1), after.AddMinutes(1));
    }

    [Fact]
    public void ResolveTokens_ShouldKeepInvalidDateTimeWindowOverrideValue()
    {
        var result = TokenService.ResolveTokens("From={{DateTimeWindow}}", tokenOverrides: new Dictionary<string, string>
        {
            ["DateTimeWindow"] = "not-a-window"
        });

        Assert.Equal("From=not-a-window", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveTokensFromSettings()
    {
        var key = NewKey("setting");
        SettingsService.Update(key, "value-a");

        var result = TokenService.ResolveTokens($"Value={{{{{key}}}}}");

        Assert.Equal("Value=value-a", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveTokensFromSecrets()
    {
        var key = NewKey("secret");
        SecretsService.Update(key, "super-secret");

        var result = TokenService.ResolveTokens(TestSecrets.Approved($"Value={{{{{key}}}}}"));

        Assert.Equal("Value=super-secret", result);
    }

    [Fact]
    public void ResolveTokens_ShouldNotShowTheValueOfASecretToken_ButStillSubstituteIt()
    {
        using var console = new ConsoleScope();
        var key = NewKey("secret");
        var secret = $"iris_{Guid.NewGuid():N}";
        SecretsService.Update(key, secret);

        var result = TokenService.ResolveTokens(TestSecrets.Approved($"Value={{{{{key}}}}}"));

        Assert.Equal($"Value={secret}", result);
        Assert.DoesNotContain(secret, console.Output);
        Assert.Contains($"Token {{{{{key}}}}} resolved with i********{secret[^1]}", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldMaskAShortSecretToken_EvenThoughItIsTooShortToRedactElsewhere()
    {
        using var console = new ConsoleScope();
        var key = NewKey("pin");
        SecretsService.Update(key, "42");

        var result = TokenService.ResolveTokens(TestSecrets.Approved($"Pin={{{{{key}}}}}"));

        Assert.Equal("Pin=42", result);
        Assert.Contains($"resolved with {SecretRedactionService.Mask}", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldStillShowTheValueOfANonSecretToken()
    {
        using var console = new ConsoleScope();
        var key = NewKey("setting");
        SettingsService.Update(key, "https://example.test");

        TokenService.ResolveTokens($"Url={{{{{key}}}}}");

        Assert.Contains($"Token {{{{{key}}}}} resolved with https://example.test", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldRedactTheSecretFromLaterOutput()
    {
        using var console = new ConsoleScope();
        var key = NewKey("secret");
        var secret = $"iris_{Guid.NewGuid():N}";
        SecretsService.Update(key, secret);

        var command = TokenService.ResolveTokens(TestSecrets.Approved($"Read-Host '{{{{{key}}}}}'"));

        Assert.Equal($"Read-Host 'i********{secret[^1]}'", SecretRedactionService.Redact(command));
    }

    [Fact]
    public void ResolveTokens_ShouldResolveMultipleTokensFromMixedSources()
    {
        var settingKey = NewKey("apiBaseUrl");
        SettingsService.Update(settingKey, "https://example.test");
        var model = new
        {
            Project = new
            {
                Repository = new
                {
                    Name = "byo"
                }
            }
        };
        var overrides = new Dictionary<string, string>
        {
            ["Tenant"] = "prod"
        };

        var text = "Tenant={{Tenant}}, Url={{" + settingKey + "}}, Repo={{Project.Repository.Name}}, Correlation={{Guid}}";

        var result = TokenService.ResolveTokens(
            text,
            model,
            overrides);

        Assert.StartsWith("Tenant=prod, Url=https://example.test, Repo=byo, Correlation=", result, StringComparison.Ordinal);
        var guidValue = result["Tenant=prod, Url=https://example.test, Repo=byo, Correlation=".Length..];
        Assert.Matches("^[0-9a-fA-F-]{36}$", guidValue);
    }

    [Fact]
    public void ResolveTokens_ShouldInsertAnOverrideValueContainingDollarSignsLiterally()
    {
        var result = TokenService.ResolveTokens("Cost={{Price}}", tokenOverrides: new Dictionary<string, string>
        {
            ["Price"] = "$0 and $$1 and ${name}"
        });

        Assert.Equal("Cost=$0 and $$1 and ${name}", result);
    }

    [Fact]
    public void ResolveTokens_ShouldNotResolveTokensInsideAResolvedValue()
    {
        var result = TokenService.ResolveTokens("A={{First}}, B={{Second}}", tokenOverrides: new Dictionary<string, string>
        {
            ["First"] = "{{Second}}",
            ["Second"] = "two"
        });

        Assert.Equal("A={{Second}}, B=two", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceAFileTokenWithTheFileContents()
    {
        var path = WriteFile("body.json", "{\n  \"name\": \"byo\"\n}");

        var result = TokenService.ResolveTokens($"Body={{{{File:{path}}}}};");

        Assert.Equal("Body={\n  \"name\": \"byo\"\n};", result);
    }

    [Fact]
    public void ResolveTokens_ShouldRemoveLineBreaksAtTheEndOfAFile_ButKeepTheOthers()
    {
        var path = WriteFile("token.txt", "  line one\r\nline two\r\n\r\n");

        var result = TokenService.ResolveTokens($"[{{{{File:{path}}}}}]");

        Assert.Equal("[  line one\r\nline two]", result);
    }

    [Fact]
    public void ResolveTokens_ShouldMatchTheFilePrefixCaseInsensitively()
    {
        var path = WriteFile("name.txt", "byo");

        var result = TokenService.ResolveTokens($"Name={{{{file:{path}}}}}");

        Assert.Equal("Name=byo", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReadAFileWhosePathHasSpacesAndSurroundingQuotes()
    {
        var path = WriteFile(Path.Combine("a folder", "my notes.md"), "notes");

        var result = TokenService.ResolveTokens($"A={{{{File:{path}}}}}, B={{{{File: \"{path}\" }}}}");

        Assert.Equal("A=notes, B=notes", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveTokensInsideAFilePath()
    {
        WriteFile(Path.Combine("prompts", "review.md"), "Review the branch.");
        var overrides = new Dictionary<string, string>
        {
            ["Prompts:Root"] = Path.Combine(_testStorageDirectory, "prompts")
        };

        var result = TokenService.ResolveTokens("{{File:{{Prompts:Root}}/review.md}} Root={{Prompts:Root}}", tokenOverrides: overrides);

        Assert.Equal($"Review the branch. Root={overrides["Prompts:Root"]}", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveARelativeFilePathAgainstTheStorageLocation()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = WriteFile(Path.Combine("prompts", "review.md"), "Review the branch.");

        var result = TokenService.ResolveTokens("Value={{File:prompts/review.md}}");

        Assert.Equal("Value=Review the branch.", result);
        Assert.Contains($"resolved with the contents of {path} ", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldNotResolveARelativeFilePathAgainstTheCurrentDirectory()
    {
        WriteFile("same.txt", "from storage");
        var currentDirectory = Path.Combine(_testStorageDirectory, "elsewhere");
        Directory.CreateDirectory(currentDirectory);
        File.WriteAllText(Path.Combine(currentDirectory, "same.txt"), "from the current directory");
        File.WriteAllText(Path.Combine(currentDirectory, "only-here.txt"), "from the current directory");
        var originalDirectory = Environment.CurrentDirectory;

        string result;
        try
        {
            Environment.CurrentDirectory = currentDirectory;
            result = TokenService.ResolveTokens("A={{File:same.txt}}, B={{File:only-here.txt}}");
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }

        Assert.Equal("A=from storage, B=", result);
    }

    [Fact]
    public void ResolveTokens_ShouldResolveAFilePathStartingWithTildeAgainstTheHomeFolder()
    {
        var path = WriteFile("home.txt", "home");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var fromHome = Path.GetRelativePath(home, path).Replace('\\', '/');

        var result = TokenService.ResolveTokens($"Value={{{{File:~/{fromHome}}}}}");

        Assert.Equal("Value=home", result);
    }

    [Fact]
    public void ResolveTokens_ShouldInsertFileContentsAsTheyAre_WithoutResolvingTokensInThem()
    {
        var path = WriteFile("script.ps1", "Write-Host \"{{Guid}} $0 $env:USERNAME {{File:missing.txt}}\"");

        var result = TokenService.ResolveTokens($"{{{{File:{path}}}}}");

        Assert.Equal("Write-Host \"{{Guid}} $0 $env:USERNAME {{File:missing.txt}}\"", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReportTheFilePath_NotItsContents()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = WriteFile("secret.txt", "do-not-show-this");

        TokenService.ResolveTokens($"Value={{{{File:{path}}}}}");

        Assert.DoesNotContain("do-not-show-this", console.Output);
        Assert.Contains($"resolved with the contents of {path} (16 characters)", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceAMissingFileWithAnEmptyString_AndWarn()
    {
        using var console = new ConsoleScope(width: 1000);
        var path = Path.Combine(_testStorageDirectory, "missing.txt");

        var result = TokenService.ResolveTokens($"Value={{{{File:{path}}}}};");

        Assert.Equal("Value=;", result);
        Assert.Contains("could not be resolved and has been replaced with an empty string", console.Output);
        Assert.Contains("missing.txt", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceAKeyWithTheContentsOfTheFileSavedUnderIt()
    {
        var key = NewKey("file");
        FilesService.Update(key, WriteFile("body.json", "{\n  \"name\": \"byo\"\n}\n\n"));

        var result = TokenService.ResolveTokens($"Body={{{{{key}}}}};");

        Assert.Equal("Body={\n  \"name\": \"byo\"\n};", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReadASavedFileAsItIsNow_NotAsItWasWhenSaved()
    {
        var key = NewKey("file");
        var path = WriteFile("prompt.md", "original");
        FilesService.Update(key, path);
        File.WriteAllText(path, "changed");

        var result = TokenService.ResolveTokens($"{{{{{key}}}}}");

        Assert.Equal("changed", result);
    }

    [Fact]
    public void ResolveTokens_ShouldInsertASavedFileWhole_WithoutAskingToChooseBetweenPipeSeparatedValues()
    {
        var key = NewKey("script");
        FilesService.Update(key, WriteFile("script.ps1", "Get-Process | Sort-Object CPU | Select-Object -First 5"));

        var result = TokenService.ResolveTokens($"{{{{{key}}}}}");

        Assert.Equal("Get-Process | Sort-Object CPU | Select-Object -First 5", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReportThePathAndSizeOfASavedFile_NotItsContents()
    {
        using var console = new ConsoleScope(width: 1000);
        var key = NewKey("file");
        var path = WriteFile("secret.txt", "do-not-show-this\n");
        FilesService.Update(key, path);

        TokenService.ResolveTokens($"Value={{{{{key}}}}}");

        Assert.DoesNotContain("do-not-show-this", console.Output);
        Assert.Contains($"Token {{{{{key}}}}} resolved with the contents of {path} (16 characters)", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceASavedFileThatIsGoneWithAnEmptyString_AndWarn()
    {
        using var console = new ConsoleScope(width: 1000);
        var key = NewKey("file");
        var path = WriteFile("gone.md", "gone");
        FilesService.Update(key, path);
        File.Delete(path);

        var result = TokenService.ResolveTokens($"Value={{{{{key}}}}};");

        Assert.Equal("Value=;", result);
        Assert.Contains($"Token {{{{{key}}}}} could not be resolved and has been replaced with an empty string", console.Output);
        Assert.Contains("gone.md", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldNotInsertContentsSavedByAnEarlierVersion_AndSayHowToSaveThePath()
    {
        using var console = new ConsoleScope(width: 1000);
        var key = NewKey("file");
        StorageService.SaveDictionary(FilesService.FilesFilePath, new Dictionary<string, string> { [key] = "do-not-show-this\n" });

        var result = TokenService.ResolveTokens($"Value={{{{{key}}}}};");

        Assert.Equal("Value=;", result);
        Assert.Contains("earlier version of BYO", console.Output);
        Assert.DoesNotContain("do-not-show-this", console.Output);
    }

    [Fact]
    public void ResolveTokens_ShouldReadAFileWhosePathIsKeptInASetting()
    {
        var path = WriteFile("notes.md", "from disk");
        var key = NewKey("path");
        SettingsService.Update(key, path);

        var result = TokenService.ResolveTokens($"{{{{File:{{{{{key}}}}}}}}}");

        Assert.Equal("from disk", result);
    }

    [Fact]
    public void ResolveTokens_ShouldReplaceAFolderPathWithAnEmptyString_AndSayItIsAFolder()
    {
        using var console = new ConsoleScope(width: 1000);

        var result = TokenService.ResolveTokens($"Value={{{{File:{_testStorageDirectory}}}}};");

        Assert.Equal("Value=;", result);
        Assert.Contains("is a folder, not a file", console.Output);
    }

    public void Dispose()
    {
        SettingsService.SettingsFilePath = _originalSettingsFilePath;
        SettingsService.SecretsFilePath = _originalSettingsSecretsFilePath;
        SecretsService.SecretsFilePath = _originalSecretsFilePath;
        SecretsService.SettingsFilePath = _originalSecretsSettingsFilePath;
        FilesService.FilesFilePath = _originalFilesFilePath;
        TokenService.FileTokenDirectoryPath = _originalFileTokenDirectoryPath;

        if (Directory.Exists(_testStorageDirectory))
        {
            Directory.Delete(_testStorageDirectory, recursive: true);
        }
    }

    private static string NewKey(string suffix)
    {
        return $"TokenServiceTests:{suffix}:{Guid.NewGuid():N}";
    }

    private string WriteFile(string relativePath, string contents)
    {
        var path = Path.Combine(_testStorageDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }
}
