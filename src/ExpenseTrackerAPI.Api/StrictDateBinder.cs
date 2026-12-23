using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ExpenseTrackerAPI.Api;

// Dates in query strings must be yyyy-MM-dd, as in JSON bodies. The built-in binder also
// takes 01/02/2026, which could mean either of two days.
public sealed class StrictDateBinder : IModelBinder, IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context) =>
        context.Metadata.UnderlyingOrModelType == typeof(DateOnly) ? this : null;

    public Task BindModelAsync(ModelBindingContext context)
    {
        var result = context.ValueProvider.GetValue(context.ModelName);
        var text = result.FirstValue;
        if (string.IsNullOrWhiteSpace(text))
            return Task.CompletedTask;

        context.ModelState.SetModelValue(context.ModelName, result);
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            context.Result = ModelBindingResult.Success(date);
        else
            context.ModelState.TryAddModelError(context.ModelName, "Not a yyyy-MM-dd date.");

        return Task.CompletedTask;
    }
}
