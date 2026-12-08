using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace RentalManager.Api.Serialization;

/// <summary>
/// Binds <see cref="DateTime"/> and <see cref="DateTime?"/> from the query string the
/// same way <see cref="UtcDateTimeConverter"/> reads a body: as an instant in UTC.
/// A value without an offset is treated as UTC.
/// </summary>
public sealed class UtcDateTimeModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        ArgumentNullException.ThrowIfNull(bindingContext);

        var values = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (values == ValueProviderResult.None)
        {
            return Task.CompletedTask;
        }

        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, values);

        var value = values.FirstValue;
        if (string.IsNullOrWhiteSpace(value))
        {
            return Task.CompletedTask;
        }

        if (!DateTimeOffset.TryParse(
                value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            bindingContext.ModelState.TryAddModelError(
                bindingContext.ModelName, $"'{value}' is not a valid date.");
            return Task.CompletedTask;
        }

        bindingContext.Result = ModelBindingResult.Success(parsed.UtcDateTime);

        return Task.CompletedTask;
    }
}

public sealed class UtcDateTimeModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var type = context.Metadata.ModelType;

        return type == typeof(DateTime) || type == typeof(DateTime?)
            ? new UtcDateTimeModelBinder()
            : null;
    }
}
