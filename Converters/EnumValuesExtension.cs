using System;
using System.Collections.Generic;
using System.Windows.Markup;


namespace ClashManager.Converters
{
    [MarkupExtensionReturnType(typeof(IEnumerable<Enum>))]
    public sealed class EnumValuesExtension : MarkupExtension
    {
        public EnumValuesExtension() { }
        public EnumValuesExtension(Type enumType) => EnumType = enumType;

        [ConstructorArgument("enumType")]
        public Type EnumType { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => Enum.GetValues(EnumType);
    }
}
