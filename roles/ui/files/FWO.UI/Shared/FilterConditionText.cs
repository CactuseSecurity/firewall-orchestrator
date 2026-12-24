using BlazorTable;

namespace FWO.Ui.Shared
{
    /// <summary>Text keys of the comparison operators offered by the custom table filters.</summary>
    public static class FilterConditionText
    {
        /// <summary>Returns the text key of the operator, the same as in the other table filters.</summary>
        /// <param name="condition">The operator.</param>
        public static string Key(NumberCondition condition) => condition switch
        {
            NumberCondition.IsEqualTo => "filter_op_equals",
            NumberCondition.IsNotEqualTo => "filter_op_not_equals",
            NumberCondition.IsGreaterThanOrEqualTo => "filter_op_greater_than_or_equal",
            NumberCondition.IsGreaterThan => "filter_op_greater_than",
            NumberCondition.IsLessThanOrEqualTo => "filter_op_less_than_or_equal",
            NumberCondition.IsLessThan => "filter_op_less_than",
            NumberCondition.IsNull => "filter_op_is_empty",
            NumberCondition.IsNotNull => "filter_op_is_not_empty",
            _ => throw new ArgumentOutOfRangeException(nameof(condition))
        };
    }
}
