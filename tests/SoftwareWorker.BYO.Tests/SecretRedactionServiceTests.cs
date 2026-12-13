using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.Tests;

public sealed class SecretRedactionServiceTests
{
    // The registry is process-wide and shared with other tests, so every test uses a value nobody else will.
    private static string NewSecret(string prefix = "iris_") => $"{prefix}{Guid.NewGuid():N}";

    [Fact]
    public void MaskValue_ShouldKeepOnlyTheFirstAndLastCharacter()
    {
        Assert.Equal("i********Z", SecretRedactionService.MaskValue("iris_abcdefghijklmnopZ"));
    }

    [Fact]
    public void MaskValue_ShouldHideTheLength_OfTheSecret()
    {
        Assert.Equal(
            SecretRedactionService.MaskValue("a123456z").Length,
            SecretRedactionService.MaskValue("a12345678901234567890z").Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("42")]
    [InlineData("abcdefg")]
    public void MaskValue_ShouldMaskShortSecretsCompletely(string? secret)
    {
        Assert.Equal(SecretRedactionService.Mask, SecretRedactionService.MaskValue(secret));
    }

    [Fact]
    public void Redact_ShouldMaskARegisteredSecretWherever_ItAppears()
    {
        var secret = NewSecret();
        SecretRedactionService.Register(secret);
        var masked = $"i********{secret[^1]}";

        var result = SecretRedactionService.Redact($"Read-Host '{secret}' -AsSecureString; echo {secret}");

        Assert.Equal($"Read-Host '{masked}' -AsSecureString; echo {masked}", result);
        Assert.DoesNotContain(secret, result);
    }

    [Fact]
    public void Redact_ShouldLeaveTextUnchanged_WhenNothingRegisteredMatches()
    {
        const string text = "Directory: C:\\qld-pre-settlement";

        Assert.Equal(text, SecretRedactionService.Redact(text));
    }

    [Fact]
    public void Redact_ShouldHandleNullAndEmptyText()
    {
        Assert.Equal(string.Empty, SecretRedactionService.Redact(null));
        Assert.Equal(string.Empty, SecretRedactionService.Redact(string.Empty));
    }

    [Fact]
    public void Register_ShouldIgnoreEmptyAndVeryShortValues_SoUnrelatedTextIsNotGarbled()
    {
        SecretRedactionService.Register(null);
        SecretRedactionService.Register("");
        SecretRedactionService.Register("   ");
        SecretRedactionService.Register("ab");

        const string text = "abab 12 ab";

        Assert.Equal(text, SecretRedactionService.Redact(text));
    }

    [Fact]
    public void Redact_ShouldMaskTheLongerSecretWhole_WhenOneSecretContainsAnother()
    {
        var inner = NewSecret("inner_");
        var outer = $"{inner}_and_more";
        SecretRedactionService.Register(inner);
        SecretRedactionService.Register(outer);

        var result = SecretRedactionService.Redact($"value={outer}");

        Assert.Equal($"value={SecretRedactionService.MaskValue(outer)}", result);
    }

    [Fact]
    public void Redact_ShouldBeCaseSensitive()
    {
        var secret = NewSecret("Case_");
        SecretRedactionService.Register(secret);

        var differentCase = secret.ToUpperInvariant();

        Assert.Equal(differentCase, SecretRedactionService.Redact(differentCase));
    }
}
