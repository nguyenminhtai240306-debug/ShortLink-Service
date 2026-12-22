using Microsoft.AspNetCore.Mvc;
using ShortLinkService.DTOs;
using ShortLinkService.Services;

namespace ShortLinkService.Controllers;

[ApiController]
[Route("api/links")]
public class LinksController : ControllerBase
{
    private readonly IShortLinkService _linkService;

    public LinksController(IShortLinkService linkService)
    {
        _linkService = linkService;
    }

    /// <summary>
    /// Lấy danh sách tất cả link rút gọn (hỗ trợ tìm kiếm, lọc trạng thái và sắp xếp)
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(List<ShortLinkResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<ShortLinkResponse>>> GetAll(
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sort = null)
    {
        var items = await _linkService.GetAllAsync(GetBaseUrl(), search, status, sort);
        return Ok(items);
    }

    /// <summary>
    /// Lấy thông tin chi tiết 1 link theo Id
    /// </summary>
    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShortLinkResponse>> GetById(int id)
    {
        var item = await _linkService.GetByIdAsync(id, GetBaseUrl());
        if (item is null)
        {
            return NotFound(new { message = $"Không tìm thấy liên kết với Id = {id}." });
        }

        return Ok(item);
    }

    /// <summary>
    /// Lấy thống kê lượt click 7 ngày gần nhất của 1 link
    /// </summary>
    [HttpGet("{id:int}/stats")]
    [ProducesResponseType(typeof(ShortLinkStatsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShortLinkStatsResponse>> GetStats(int id)
    {
        var stats = await _linkService.GetStatsAsync(id);
        if (stats is null)
        {
            return NotFound(new { message = $"Không tìm thấy liên kết với Id = {id}." });
        }

        return Ok(stats);
    }

    /// <summary>
    /// Tạo mới một link rút gọn
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ShortLinkResponse>> Create([FromBody] CreateShortLinkRequest request)
    {
        var result = await _linkService.CreateAsync(request, GetBaseUrl());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return CreatedAtAction(nameof(GetById), new { id = result.Data!.Id }, result.Data);
    }

    /// <summary>
    /// Cập nhật thông tin link rút gọn
    /// </summary>
    [HttpPut("{id:int}")]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ShortLinkResponse>> Update(int id, [FromBody] UpdateShortLinkRequest request)
    {
        var result = await _linkService.UpdateAsync(id, request, GetBaseUrl());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Bật/tắt nhanh trạng thái hoạt động của link
    /// </summary>
    [HttpPatch("{id:int}/toggle")]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShortLinkResponse>> ToggleStatus(int id)
    {
        var updated = await _linkService.ToggleStatusAsync(id, GetBaseUrl());
        if (updated is null)
        {
            return NotFound(new { message = $"Không tìm thấy liên kết với Id = {id}." });
        }

        return Ok(updated);
    }

    /// <summary>
    /// Xóa một link rút gọn
    /// </summary>
    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id)
    {
        var deleted = await _linkService.DeleteAsync(id);
        if (!deleted)
        {
            return NotFound(new { message = $"Không tìm thấy liên kết với Id = {id}." });
        }

        return NoContent();
    }

    private string GetBaseUrl() => $"{Request.Scheme}://{Request.Host}";
}
