using ShortLinkService.DTOs;
using ShortLinkService.Validators;

namespace ShortLinkService.Tests.Validators;

public class ShortLinkValidatorTests
{
    private readonly CreateShortLinkRequestValidator _createValidator = new();
    private readonly UpdateShortLinkRequestValidator _updateValidator = new();

    [Fact]
    public void CreateValidator_ValidRequestWithoutAlias_ShouldPass()
    {
        var request = new CreateShortLinkRequest
        {
            OriginalUrl = "https://learn.microsoft.com/en-us/aspnet/core/",
            Title = "ASP.NET Core Docs"
        };

        var result = _createValidator.Validate(request);

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("google.com")]
    [InlineData("ftp://files.example.com/test.zip")]
    public void CreateValidator_InvalidUrl_ShouldFail(string invalidUrl)
    {
        var request = new CreateShortLinkRequest { OriginalUrl = invalidUrl };

        var result = _createValidator.Validate(request);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateShortLinkRequest.OriginalUrl));
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("ma co khoang trang")]
    [InlineData("swagger")]
    [InlineData("api")]
    public void CreateValidator_InvalidOrReservedShortCode_ShouldFail(string badCode)
    {
        var request = new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com",
            ShortCode = badCode
        };

        var result = _createValidator.Validate(request);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateShortLinkRequest.ShortCode));
    }

    [Fact]
    public void CreateValidator_PastExpiresAt_ShouldFail()
    {
        var request = new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com",
            ExpiresAt = DateTime.UtcNow.AddDays(-2)
        };

        var result = _createValidator.Validate(request);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateShortLinkRequest.ExpiresAt));
    }

    [Fact]
    public void UpdateValidator_EmptyShortCode_ShouldFail()
    {
        var request = new UpdateShortLinkRequest
        {
            OriginalUrl = "https://example.com",
            ShortCode = ""
        };

        var result = _updateValidator.Validate(request);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateShortLinkRequest.ShortCode));
    }
}
