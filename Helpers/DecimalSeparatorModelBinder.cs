using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Globalization;

namespace CleanHub.Helpers
{
    /// <summary>
    /// Броеви од формите: прифаќа и запирка и точка како децимален знак.
    /// "35,4" и "35.4" -> 35.4  (порано, во mk-MK, "66.67" се читаше како 6667).
    /// Ако има и двата знака, последниот е децималниот: "1.234,56" / "1,234.56" -> 1234.56.
    /// </summary>
    public class DecimalSeparatorModelBinder : IModelBinder
    {
        public Task BindModelAsync(ModelBindingContext bindingContext)
        {
            ArgumentNullException.ThrowIfNull(bindingContext);

            var modelName = bindingContext.ModelName;
            var valueProviderResult = bindingContext.ValueProvider.GetValue(modelName);
            if (valueProviderResult == ValueProviderResult.None)
                return Task.CompletedTask;

            bindingContext.ModelState.SetModelValue(modelName, valueProviderResult);

            var metadata = bindingContext.ModelMetadata;
            var type = metadata.UnderlyingOrModelType;
            var raw = valueProviderResult.FirstValue;

            if (string.IsNullOrWhiteSpace(raw))
            {
                if (metadata.IsReferenceOrNullableType)
                {
                    bindingContext.Result = ModelBindingResult.Success(null);
                }
                else
                {
                    bindingContext.ModelState.TryAddModelError(modelName,
                        metadata.ModelBindingMessageProvider.ValueMustNotBeNullAccessor(raw ?? ""));
                }
                return Task.CompletedTask;
            }

            var normalized = Normalize(raw);
            const NumberStyles styles = NumberStyles.Float;
            var culture = CultureInfo.InvariantCulture;

            object? model = null;
            bool ok;

            if (type == typeof(float))
            {
                ok = float.TryParse(normalized, styles, culture, out var f);
                model = f;
            }
            else if (type == typeof(double))
            {
                ok = double.TryParse(normalized, styles, culture, out var d);
                model = d;
            }
            else
            {
                ok = decimal.TryParse(normalized, styles, culture, out var m);
                model = m;
            }

            if (ok)
            {
                bindingContext.Result = ModelBindingResult.Success(model);
            }
            else
            {
                bindingContext.ModelState.TryAddModelError(modelName,
                    metadata.ModelBindingMessageProvider.AttemptedValueIsInvalidAccessor(raw, metadata.DisplayName ?? metadata.Name ?? modelName));
            }

            return Task.CompletedTask;
        }

        private static string Normalize(string value)
        {
            var s = value.Trim().Replace(" ", "").Replace(" ", "");

            int lastComma = s.LastIndexOf(',');
            int lastDot = s.LastIndexOf('.');

            if (lastComma >= 0 && lastDot >= 0)
            {
                // последниот знак е децимален, другиот е за илјадници
                return lastComma > lastDot
                    ? s.Replace(".", "").Replace(',', '.')
                    : s.Replace(",", "");
            }

            return s.Replace(',', '.');
        }
    }

    public class DecimalSeparatorModelBinderProvider : IModelBinderProvider
    {
        private static readonly DecimalSeparatorModelBinder Binder = new();

        public IModelBinder? GetBinder(ModelBinderProviderContext context)
        {
            var type = context.Metadata.UnderlyingOrModelType;

            return type == typeof(float) || type == typeof(double) || type == typeof(decimal)
                ? Binder
                : null;
        }
    }
}
