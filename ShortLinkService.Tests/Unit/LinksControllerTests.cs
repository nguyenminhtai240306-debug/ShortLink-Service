using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShortLinkService.Controllers;
using ShortLinkService.DTOs;
using ShortLinkService.Services;

namespace ShortLinkService.Tests.Unit;

public class LinksControllerTests
{
    private readonly Mock<IShortLinkService> _mockService;
    private readonly LinksController _linksController;
    private readonly RedirectController _redirectController;

    public LinksControllerTests()
    {
        _mockService = new Mock<IShortLinkService>();

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Scheme = "http";
        httpContext.Request.Host = new HostString("localhost", 5022);

        _linksController = new LinksController(_mockService.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        _redirectController = new RedirectController(_mockService.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    [Fact]
    public async Task GetAll_ShouldReturnOkWithLinksList()
    {
        var sample = new List<ShortLinkResponse>
        {
            new() { Id = 1, ShortCode = "demo-1", ShortUrl = "http://localhost:5022/demo-1", OriginalUrl = "https://example.com", IsActive = true }
        };

        _mockService
            .Setup(s => s.GetAllAsync("http://localhost:5022", null, null, null))
            .ReturnsAsync(sample);

        var actionResult = await _linksController.GetAll();

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var items = Assert.IsType<List<ShortLinkResponse>>(okResult.Value);
        Assert.Single(items);
        Assert.Equal("demo-1", items[0].ShortCode);
    }

    [Fact]
    public async Task GetById_WhenNotFound_ShouldReturn404()
    {
        _mockService
            .Setup(s => s.GetByIdAsync(999, "http://localhost:5022"))
            .ReturnsAsync((ShortLinkResponse?)null);

        var actionResult = await _linksController.GetById(999);

        Assert.IsType<NotFoundObjectResult>(actionResult.Result);
    }

    [Fact]
    public async Task Create_WhenDuplicateCode_ShouldReturn409Conflict()
    {
        var req = new CreateShortLinkRequest { OriginalUrl = "https://example.com", ShortCode = "dup-code" };
        _mockService
            .Setup(s => s.CreateAsync(req, "http://localhost:5022"))
            .ReturnsAsync(new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "Mã đã tồn tại", StatusCode: 409));

        var actionResult = await _linksController.Create(req);

        var statusResult = Assert.IsType<ObjectResult>(actionResult.Result);
        Assert.Equal(StatusCodes.Status409Conflict, statusResult.StatusCode);
    }

    [Fact]
    public async Task Delete_WhenFound_ShouldReturn204NoContent()
    {
        _mockService.Setup(s => s.DeleteAsync(1)).ReturnsAsync(true);

        var result = await _linksController.Delete(1);

        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task Redirect_WhenActive_ShouldReturn302Redirect()
    {
        _mockService
            .Setup(s => s.ResolveAndTrackClickAsync("abc123", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new ShortLinkService.Services.RedirectResult(true, "https://dotnet.microsoft.com/"));

        var result = await _redirectController.RedirectToOriginalUrl("abc123");

        var redirect = Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectResult>(result);
        Assert.Equal("https://dotnet.microsoft.com/", redirect.Url);
        Assert.False(redirect.Permanent);
    }

    [Fact]
    public async Task Redirect_WhenInactive_ShouldReturn410Gone()
    {
        _mockService
            .Setup(s => s.ResolveAndTrackClickAsync("paused-1", It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new ShortLinkService.Services.RedirectResult(false, null, RedirectFailureReason.Inactive));

        var result = await _redirectController.RedirectToOriginalUrl("paused-1");

        var objResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status410Gone, objResult.StatusCode);
    }
}
