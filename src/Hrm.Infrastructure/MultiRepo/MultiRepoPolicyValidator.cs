using Hrm.Application.Abstractions.MultiRepo;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.MultiRepo;

public sealed class MultiRepoPolicyValidator : IValidateOptions<MultiRepoPolicy>
{
    public ValidateOptionsResult Validate(string? name, MultiRepoPolicy options)
    {
        try
        {
            options.Validate();
            return ValidateOptionsResult.Success;
        }
        catch (Exception ex) when (ex is ArgumentException or MultiRepoException)
        {
            return ValidateOptionsResult.Fail(
                "Invalid MultiRepo repository bindings, validation commands or polling interval."
            );
        }
    }
}
