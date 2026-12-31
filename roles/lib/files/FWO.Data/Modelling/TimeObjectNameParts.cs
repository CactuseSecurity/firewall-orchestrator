namespace FWO.Data.Modelling
{
    /// <summary>
    /// The parts a generated time object name is built from, see <see cref="ModellingTimeObjectNaming.FreeName(TimeObjectNameParts, Func{string, bool})"/>.
    /// </summary>
    /// <param name="Prefix">Fixed text at the start, e.g. the prefix of the requester or of the approver; shortened if the name gets too long.</param>
    /// <param name="DatePart">The end date, or for a time object without end the start date followed by <see cref="ModellingTimeObjectNaming.kOpenEndMarker"/>.</param>
    /// <param name="Suffix">Fixed text at the end, e.g. the origin suffix; never shortened, so that the rule expiry report still finds it.</param>
    public sealed record TimeObjectNameParts(string Prefix, string DatePart, string Suffix);
}
