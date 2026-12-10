using Microsoft.AspNetCore.Identity;

namespace Wms.Data;

public sealed class ApplicationPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const int MinLength = 3;
    public const int MaxLength = 100;
    public const string LengthErrorMessage = "Пароль должен содержать от 3 до 100 символов.";

    public Task<IdentityResult> ValidateAsync(
        UserManager<ApplicationUser> manager,
        ApplicationUser user,
        string? password)
    {
        var result = password?.Length is >= MinLength and <= MaxLength
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError
            {
                Code = "InvalidPasswordLength",
                Description = LengthErrorMessage
            });

        return Task.FromResult(result);
    }
}
