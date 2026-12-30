using System.Globalization;

namespace HiveCalc.Core;

/// <summary>Restricted arithmetic used by buffs.json. No reflection, variables other than x, or script execution.</summary>
public static class BuffFormula
{
    public static double Evaluate(string formula, double x)
    {
        if (formula.Length > 512) throw new FormatException("Buff formula is too long.");
        int i = 0;
        bool Take(string token)
        {
            while (i < formula.Length && char.IsWhiteSpace(formula[i])) i++;
            if (!formula.AsSpan(i).StartsWith(token, StringComparison.Ordinal)) return false;
            i += token.Length;
            return true;
        }
        void Expect(string token)
        {
            if (!Take(token)) throw new FormatException($"Expected '{token}' in buff formula at {i}.");
        }
        double Atom()
        {
            if (Take("-")) return -Atom();
            if (Take("+")) return Atom();
            if (Take("x")) return x;
            bool power = Take("pow"), floor = !power && Take("floor");
            if (power || floor || Take("("))
            {
                if (power || floor) Expect("(");
                double v = Expression();
                if (power) { Expect(","); v = Math.Pow(v, Expression()); }
                Expect(")");
                return floor ? Math.Floor(v) : v;
            }
            int start = i;
            while (i < formula.Length && (char.IsAsciiDigit(formula[i]) || formula[i] == '.')) i++;
            return double.Parse(formula.AsSpan(start, i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
        double Term()
        {
            double v = Atom();
            while (true)
            {
                if (Take("*")) v *= Atom();
                else if (Take("/")) v /= Atom();
                else return v;
            }
        }
        double Expression()
        {
            double v = Term();
            while (true)
            {
                if (Take("+")) v += Term();
                else if (Take("-")) v -= Term();
                else return v;
            }
        }
        double result = Expression();
        if (i != formula.Length || !double.IsFinite(result)) throw new FormatException($"Invalid buff formula '{formula}'.");
        return result;
    }
}
