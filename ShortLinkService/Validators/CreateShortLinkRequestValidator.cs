using FluentValidation;
using ShortLinkService.DTOs;

namespace ShortLinkService.Validators;

public class CreateShortLinkRequestValidator : AbstractValidator<CreateShortLinkRequest>
{
    public CreateShortLinkRequestValidator()
    {
        RuleFor(x => x.OriginalUrl)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("URL gốc không được để trống.")
            .MaximumLength(2048).WithMessage("URL gốc tối đa 2048 ký tự.")
            .Must(ShortLinkValidationRules.IsValidHttpUrl)
            .WithMessage("URL gốc không hợp lệ. URL phải bắt đầu bằng http:// hoặc https://.");

        When(x => !string.IsNullOrWhiteSpace(x.ShortCode), () =>
        {
            RuleFor(x => x.ShortCode)
                .Cascade(CascadeMode.Stop)
                .Must(ShortLinkValidationRules.IsValidShortCodeFormat)
                .WithMessage("Mã rút gọn chỉ được gồm chữ cái, số, dấu gạch ngang (-) hoặc gạch dưới (_), dài từ 3 đến 40 ký tự.")
                .Must(ShortLinkValidationRules.IsNotReservedCode)
                .WithMessage(x => $"Mã '{x.ShortCode?.Trim()}' trùng với đường dẫn hệ thống. Vui lòng chọn mã khác.");
        });

        When(x => !string.IsNullOrWhiteSpace(x.Title), () =>
        {
            RuleFor(x => x.Title)
                .MaximumLength(200).WithMessage("Tên gợi nhớ / ghi chú tối đa 200 ký tự.");
        });

        When(x => x.ExpiresAt.HasValue, () =>
        {
            RuleFor(x => x.ExpiresAt)
                .Must(ShortLinkValidationRules.IsTodayOrFuture)
                .WithMessage("Ngày hết hạn phải từ hôm nay trở về sau.");
        });
    }
}

public class PublicShortenRequestValidator : AbstractValidator<PublicShortenRequest>
{
    public PublicShortenRequestValidator()
    {
        RuleFor(x => x.OriginalUrl)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("URL gốc không được để trống.")
            .MaximumLength(2048).WithMessage("URL gốc tối đa 2048 ký tự.")
            .Must(ShortLinkValidationRules.IsValidHttpUrl)
            .WithMessage("URL gốc không hợp lệ. URL phải bắt đầu bằng http:// hoặc https://.");
    }
}
