using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class WholeNumberMetadata : IDisplayMetadataProvider
{
    private static bool IsDecimal(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(decimal);

    public void CreateDisplayMetadata(DisplayMetadataProviderContext context)
    {
        if (!IsDecimal(context.Key.ModelType)) return;
        context.DisplayMetadata.DisplayFormatString = "{0:" + InputNumbers.EditFormat + "}";
        context.DisplayMetadata.EditFormatString = context.DisplayMetadata.DisplayFormatString;
        context.DisplayMetadata.HasNonDefaultEditFormat = true;
    }
}

public sealed class WholeNumberValidatorProvider : IMetadataBasedModelValidatorProvider
{
    private static readonly IModelValidator Validator = new WholeNumberValidator();
    private static bool Applies(Type modelType, IEnumerable<object> validatorMetadata) =>
        (Nullable.GetUnderlyingType(modelType) ?? modelType) == typeof(decimal)
        && !validatorMetadata.OfType<QuantityAttribute>().Any();
    public bool HasValidators(Type modelType, IList<object> validatorMetadata) => Applies(modelType, validatorMetadata);

    public void CreateValidators(ModelValidatorProviderContext context)
    {
        if (Applies(context.ModelMetadata.ModelType, context.ModelMetadata.ValidatorMetadata))
            context.Results.Add(new ValidatorItem { Validator = Validator, IsReusable = true });
    }

    private sealed class WholeNumberValidator : IModelValidator
    {
        public IEnumerable<ModelValidationResult> Validate(ModelValidationContext context)
        {
            if (context.Model is decimal amount && !InputNumbers.IsWhole(amount))
                yield return new ModelValidationResult(null, $"{context.ModelMetadata.GetDisplayName()} phải là số nguyên không âm, tối đa 16 chữ số.");
        }
    }
}
