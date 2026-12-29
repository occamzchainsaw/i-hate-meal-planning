using System.Globalization;

namespace MealPlanning.Core;

public static class Amounts
{
    /// <summary>Turns kg into g, l into ml and so on, so amounts of the same thing can be added up.</summary>
    public static (decimal Factor, string Unit) Base(string unit)
    {
        var u = unit.Trim().TrimEnd('.').ToLowerInvariant();
        return u switch
        {
            "g" or "gram" or "grams" => (1, "g"),
            "kg" or "kilo" or "kilogram" or "kilograms" => (1000, "g"),
            "ml" or "millilitre" or "milliliter" or "millilitres" or "milliliters" => (1, "ml"),
            "cl" => (10, "ml"),
            "dl" => (100, "ml"),
            "l" or "litre" or "liter" or "litres" or "liters" => (1000, "ml"),
            "tbsp" or "tablespoon" or "tablespoons" => (1, "tbsp"),
            "tsp" or "teaspoon" or "teaspoons" => (1, "tsp"),
            "pc" or "pcs" or "piece" or "pieces" or "x" => (1, ""),
            _ => (1, u),
        };
    }

    public static string Format(decimal? amount, string unit)
    {
        if (amount is not { } a) return "";
        var (factor, u) = Base(unit);
        a *= factor;
        if (u is "g" or "ml")
        {
            if (a >= 1000) return Number(Math.Round(a / 1000, 2)) + (u == "g" ? " kg" : " l");
            return Number(a >= 10 ? Math.Round(a, 0, MidpointRounding.AwayFromZero) : Math.Round(a, 1)) + " " + u;
        }
        return (Fraction(a) + " " + u).TrimEnd();
    }

    /// <summary>Counts and spoons read better as ⅓ than as 0.33.</summary>
    static string Fraction(decimal a)
    {
        var whole = Math.Floor(a);
        var rest = a - whole;
        (decimal Value, string Text)[] known = [(0, ""), (0.25m, "¼"), (1 / 3m, "⅓"), (0.5m, "½"), (2 / 3m, "⅔"), (0.75m, "¾"), (1, "")];
        var (value, text) = known.MinBy(k => Math.Abs(k.Value - rest));
        if (Math.Abs(value - rest) > 0.02m) return Number(Math.Round(a, 2));
        if (value == 1) whole++;
        return whole == 0 && text != "" ? text : Number(whole) + text;
    }

    static string Number(decimal a) => a.ToString("0.##", CultureInfo.InvariantCulture);
}
