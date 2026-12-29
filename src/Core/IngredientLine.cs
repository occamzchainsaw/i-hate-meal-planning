using System.Globalization;
using System.Text.RegularExpressions;

namespace MealPlanning.Core;

/// <summary>Reads and writes an ingredient as one line of text, such as "450 g chicken" or "½ onion".</summary>
public static partial class IngredientLine
{
    static readonly HashSet<string> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        "g", "gram", "grams", "kg", "ml", "cl", "dl", "l", "litre", "litres", "tbsp", "tsp", "tablespoon", "tablespoons", "teaspoon", "teaspoons",
        "slice", "slices", "clove", "cloves", "can", "cans", "tin", "tins", "jar", "jars", "pack", "packs", "bunch", "pinch", "pcs",
    };

    const string Fractions = "¼½¾⅓⅔";
    static readonly decimal[] FractionValues = [0.25m, 0.5m, 0.75m, 1 / 3m, 2 / 3m];

    [GeneratedRegex(@"^\s*(?:(?<w>\d+)\s+(?<a>\d+)/(?<b>\d+)|(?<a>\d+)/(?<b>\d+)|(?<n>\d+(?:[.,]\d+)?)?\s*(?<f>[¼½¾⅓⅔])?)\s*(?<rest>.*)$")]
    private static partial Regex Pattern();

    /// <param name="knownUnits">Units already used in the recipe, so an unusual one survives editing.</param>
    public static Ingredient? Parse(string line, IEnumerable<string>? knownUnits = null)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var m = Pattern().Match(line);
        var rest = m.Groups["rest"].Value.Trim();
        decimal? amount = null;
        if (m.Groups["b"].Success)
        {
            if (Number(m, "b") is not 0 and var b) amount = Number(m, "w") + Number(m, "a") / b;
        }
        else if (m.Groups["n"].Success || m.Groups["f"].Success)
            amount = Number(m, "n") + (m.Groups["f"].Success ? FractionValues[Fractions.IndexOf(m.Groups["f"].Value[0])] : 0);

        if (amount is null or 0 || rest == "") return new(line.Trim());

        var space = rest.IndexOf(' ');
        if (space > 0)
        {
            var first = rest[..space];
            if (Units.Contains(first) || (knownUnits?.Contains(first, StringComparer.OrdinalIgnoreCase) ?? false))
                return new(rest[(space + 1)..].Trim(), amount, first);
        }
        return new(rest, amount);
    }

    public static string Format(Ingredient i) =>
        i.Amount is null ? i.Name : $"{(i.Unit.Trim() is "" ? Amounts.Format(i.Amount, "") : $"{i.Amount.Value.ToString("0.###", CultureInfo.InvariantCulture)} {i.Unit.Trim()}")} {i.Name}";

    static decimal Number(Match m, string group) =>
        m.Groups[group].Success ? decimal.Parse(m.Groups[group].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : 0;
}
