using SoftwareWorker.BYO.CLI.Service;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.Tests;

public sealed class SecretsTransferServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, string> Secrets = new()
    {
        ["Atlassian:User"] = "leo@example.com",
        ["Atlassian:Key"] = "s3cr3t-✓-" + new string('x', 3000),
        ["Database:Password"] = "p@ss \"quoted\" \\ word"
    };

    [Fact]
    public void GenerateCode_ShouldReturnThirtyUnambiguousCharacters_InGroupsOfFive()
    {
        var code = SecretsTransferService.GenerateCode();

        Assert.Matches("^([0-9A-HJKMNP-TV-Z]{5}-){5}[0-9A-HJKMNP-TV-Z]{5}$", code);
        Assert.NotEqual(code, SecretsTransferService.GenerateCode());
    }

    [Fact]
    public void ExportAndImport_ShouldRoundTripSecrets()
    {
        var code = SecretsTransferService.GenerateCode();

        var file = SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now);

        Assert.Equal(Secrets, SecretsTransferService.Import(file, code, Now));
    }

    [Fact]
    public void Export_ShouldRevealNeitherNamesNorValues_AndRecordTheDates()
    {
        var file = SecretsTransferService.Export(Secrets, SecretsTransferService.GenerateCode(), TimeSpan.FromHours(24), Now);

        Assert.DoesNotContain("Atlassian", file);
        Assert.DoesNotContain("Database", file);
        Assert.DoesNotContain("leo@example.com", file);

        var json = JsonNode.Parse(file)!;
        Assert.Equal("byo-secrets-transfer", (string?)json["format"]);
        Assert.Equal(1, (int?)json["version"]);
        Assert.Equal("2026-12-09T10:00:00Z", (string?)json["created"]);
        Assert.Equal("2026-12-10T10:00:00Z", (string?)json["expires"]);
    }

    [Fact]
    public void Export_ShouldEncryptDifferentlyEveryTime()
    {
        var code = SecretsTransferService.GenerateCode();

        var first = JsonNode.Parse(SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now))!;
        var second = JsonNode.Parse(SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now))!;

        Assert.NotEqual((string?)first["salt"], (string?)second["salt"]);
        Assert.NotEqual((string?)first["data"], (string?)second["data"]);
    }

    [Fact]
    public void Import_ShouldAcceptTheCodeAsPeopleTypeIt()
    {
        var code = SecretsTransferService.GenerateCode();
        var file = SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now);

        // Lower case, spaces for dashes, and the letters people type for the digits 0 and 1.
        var typed = "  " + code.ToLowerInvariant().Replace('-', ' ').Replace('0', 'o').Replace('1', 'l') + " ";

        Assert.Equal(Secrets, SecretsTransferService.Import(file, typed, Now));
        Assert.Equal(Secrets, SecretsTransferService.Import(file, code.Replace("-", string.Empty).Replace('1', 'I'), Now));
    }

    [Fact]
    public void Import_ShouldRejectAnotherCode()
    {
        var file = SecretsTransferService.Export(Secrets, SecretsTransferService.GenerateCode(), TimeSpan.FromHours(1), Now);

        var exception = Assert.Throws<SecretsTransferException>(
            () => SecretsTransferService.Import(file, SecretsTransferService.GenerateCode(), Now));

        Assert.Contains("The transfer code is wrong, or the file was changed", exception.Message);
    }

    [Theory]
    [InlineData("expires")]
    [InlineData("created")]
    [InlineData("salt")]
    public void Import_ShouldRejectAFileWhoseHeaderWasChanged(string field)
    {
        var code = SecretsTransferService.GenerateCode();
        var json = JsonNode.Parse(SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now))!;
        json[field] = field == "salt" ? Convert.ToBase64String(new byte[32]) : "2099-01-01T00:00:00Z";

        var exception = Assert.Throws<SecretsTransferException>(
            () => SecretsTransferService.Import(json.ToJsonString(), code, Now));

        Assert.Contains("the file was changed", exception.Message);
    }

    [Fact]
    public void Import_ShouldRejectAFileWhoseDataWasChanged()
    {
        var code = SecretsTransferService.GenerateCode();
        var json = JsonNode.Parse(SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now))!;
        var data = Convert.FromBase64String((string)json["data"]!);
        data[0] ^= 0x01;
        json["data"] = Convert.ToBase64String(data);

        Assert.Throws<SecretsTransferException>(() => SecretsTransferService.Import(json.ToJsonString(), code, Now));
    }

    [Fact]
    public void Import_ShouldRejectAnExpiredFile_AndAcceptItUntilThen()
    {
        var code = SecretsTransferService.GenerateCode();
        var file = SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(2), Now);

        Assert.Equal(Secrets, SecretsTransferService.Import(file, code, Now.AddHours(2)));

        var exception = Assert.Throws<SecretsTransferException>(
            () => SecretsTransferService.Import(file, code, Now.AddHours(2).AddSeconds(1)));

        Assert.Contains("This transfer file expired on", exception.Message);
        Assert.Contains("Export the secrets again.", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCDE")]
    [InlineData("7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFG")]     // one character short
    [InlineData("7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFG!")]    // not a letter or digit
    [InlineData("7KQ2M-9XWTP-4HJ6R-BCN8D-V3YZA-5EFGU")]    // U is not used in codes
    public void Import_ShouldRejectSomethingThatIsNotACode(string code)
    {
        var file = SecretsTransferService.Export(Secrets, SecretsTransferService.GenerateCode(), TimeSpan.FromHours(1), Now);

        var exception = Assert.Throws<SecretsTransferException>(() => SecretsTransferService.Import(file, code, Now));

        Assert.Contains("A transfer code has 30 letters and digits", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"format":"something-else","version":1}""")]
    [InlineData("""{"format":"byo-secrets-transfer","version":1}""")]
    [InlineData("""{"format":"byo-secrets-transfer","version":1,"salt":"!!","nonce":"!!","tag":"!!","data":"!!"}""")]
    public void Import_ShouldRejectWhatIsNotATransferFile(string content)
    {
        var exception = Assert.Throws<SecretsTransferException>(
            () => SecretsTransferService.Import(content, SecretsTransferService.GenerateCode(), Now));

        Assert.Equal("This is not a secrets transfer file made by 'byo configuration secrets export'.", exception.Message);
    }

    [Fact]
    public void Import_ShouldAskForANewerByo_WhenTheFileUsesANewerFormat()
    {
        var code = SecretsTransferService.GenerateCode();
        var json = JsonNode.Parse(SecretsTransferService.Export(Secrets, code, TimeSpan.FromHours(1), Now))!;
        json["version"] = 2;

        var exception = Assert.Throws<SecretsTransferException>(
            () => SecretsTransferService.Import(json.ToJsonString(), code, Now));

        Assert.Contains("format version 2", exception.Message);
        Assert.Contains("Update BYO", exception.Message);
    }

    [Fact]
    public void Export_ShouldRejectNothingToExport_AndLifetimesOutOfRange()
    {
        var code = SecretsTransferService.GenerateCode();

        Assert.Throws<SecretsTransferException>(() => SecretsTransferService.Export(new Dictionary<string, string>(), code, TimeSpan.FromHours(1), Now));
        Assert.Throws<SecretsTransferException>(() => SecretsTransferService.Export(Secrets, code, TimeSpan.Zero, Now));
        Assert.Throws<SecretsTransferException>(() => SecretsTransferService.Export(Secrets, code, TimeSpan.FromDays(31), Now));
        Assert.Throws<SecretsTransferException>(() => SecretsTransferService.Export(Secrets, "not a code", TimeSpan.FromHours(1), Now));
    }

    [Theory]
    [InlineData("*", "Atlassian:Key,Atlassian:User,Database:Password")]
    [InlineData("Atlassian:", "Atlassian:Key,Atlassian:User")]
    [InlineData("Atlassian:User", "Atlassian:User")]
    [InlineData(" Database: , Atlassian:Key ,", "Atlassian:Key,Database:Password")]
    [InlineData("atlassian:", "")]
    [InlineData("Missing", "")]
    [InlineData(",", "")]
    public void Select_ShouldMatchKeysAndPrefixes_AndEverythingForAStar(string keys, string expected)
    {
        var selected = SecretsTransferService.Select(Secrets, keys);

        Assert.Equal(expected, string.Join(',', selected.Keys.Order(StringComparer.Ordinal)));
        Assert.All(selected, secret => Assert.Equal(Secrets[secret.Key], secret.Value));
    }
}
