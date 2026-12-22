using System.ComponentModel.DataAnnotations;

namespace ShortLinkService.DTOs;

public class UpdateShortLinkRequest
{
    [Required(ErrorMessage = "URL gốc không được để trống.")]
    [MaxLength(2048, ErrorMessage = "URL gốc tối đa 2048 ký tự.")]
    public string OriginalUrl { get; set; } = string.Empty;

    [Required(ErrorMessage = "Mã rút gọn không được để trống.")]
    [MaxLength(40, ErrorMessage = "Mã rút gọn tối đa 40 ký tự.")]
    public string ShortCode { get; set; } = string.Empty;

    [MaxLength(200, ErrorMessage = "Tên gợi nhớ tối đa 200 ký tự.")]
    public string? Title { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public bool? IsActive { get; set; }
}
