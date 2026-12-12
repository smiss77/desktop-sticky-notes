using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace DesktopStickyNotes;

internal static class NoteCalculator
{
    internal const int MaxLength = 192;

    internal static bool UsesAngleUnit(string text) =>
        Regex.IsMatch(text, @"(?:sin|cos|tan)\s*[(（]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool TryCalculate(string text, out string answer, bool radians = false)
    {
        answer = "";
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) return false;
        var formula = text.ToLowerInvariant().Replace('×', '*').Replace('÷', '/').Replace('−', '-')
            .Replace('（', '(').Replace('）', ')').Replace("√", "sqrt");
        try
        {
            // Keep the original decimal arithmetic for everyday sums. Scientific expressions also need exponents outside decimal's range.
            var scientific = formula.Any(c => char.IsAsciiLetter(c) || c is 'π' or '^' or '!');
            answer = scientific
                ? new Parser<double>(formula, radians).Read().ToString("G15", CultureInfo.InvariantCulture)
                : new Parser<decimal>(formula, radians).Read().ToString("0.############################", CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception ex) when (ex is ArithmeticException or FormatException) { return false; }
    }

    private sealed class Parser<T>(string text, bool radians) where T : INumber<T>
    {
        private int _position;
        private char Current => _position < text.Length ? text[_position] : '\0';

        public T Read()
        {
            var value = Sum();
            SkipSpace();
            if (_position != text.Length) throw new FormatException();
            return value == T.Zero ? T.Zero : value;
        }

        private T Sum()
        {
            var value = Product();
            while (true)
            {
                if (Take('+')) value = Finite(value + Product());
                else if (Take('-')) value = Finite(value - Product());
                else return value;
            }
        }

        private T Product()
        {
            var value = Unary();
            while (true)
            {
                if (Take('*')) value = Finite(value * Unary());
                else if (Take('/')) value = Finite(value / Unary());
                else if (text.AsSpan(_position).StartsWith("mod", StringComparison.Ordinal))
                {
                    _position += 3;
                    value = Finite(value % Unary());
                }
                else if (Current is '(' or 'π' || char.IsAsciiLetter(Current)) value = Finite(value * Unary());
                else return value;
            }
        }

        private T Unary()
        {
            if (Take('-')) return -Unary();
            if (Take('+')) return Unary();
            var value = Atom();
            while (true)
            {
                if (Take('%')) value /= T.CreateChecked(100);
                else if (Take('!')) value = Factorial(value);
                else break;
            }
            // The exponent can itself be signed or another power: -2^2 = -4, 2^-3 = 0.125.
            return Take('^') ? Finite(T.CreateChecked(Math.Pow(double.CreateChecked(value), double.CreateChecked(Unary())))) : value;
        }

        private T Atom()
        {
            if (Take('(')) return GroupContents();
            if (Take('π')) return T.CreateChecked(Math.PI);
            var start = _position;
            if (char.IsAsciiLetter(Current))
            {
                while (char.IsAsciiLetter(Current)) _position++;
                var name = text[start.._position];
                if (name == "pi") return T.CreateChecked(Math.PI);
                if (name == "e") return T.CreateChecked(Math.E);
                if (!Take('(')) throw new FormatException();
                return Finite(T.CreateChecked(Function(name, double.CreateChecked(GroupContents()))));
            }

            while (char.IsAsciiDigit(Current) || Current == '.') _position++;
            if (_position == start) throw new FormatException();
            if (Current == 'e')
            {
                var digits = _position + 1;
                if (digits < text.Length && text[digits] is '+' or '-') digits++;
                if (digits < text.Length && char.IsAsciiDigit(text[digits]))
                {
                    _position = digits;
                    while (char.IsAsciiDigit(Current)) _position++;
                }
            }
            return Finite(T.Parse(text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        private T GroupContents()
        {
            var value = Sum();
            if (!Take(')')) throw new FormatException();
            return value;
        }

        private double Function(string name, double x)
        {
            var halfTurns = radians ? x / Math.PI : x / 180;
            return name switch
            {
                "sin" => radians ? Math.Sin(x) : double.SinPi(halfTurns),
                "cos" => radians ? Math.Cos(x) : double.CosPi(halfTurns),
                "tan" => double.CosPi(halfTurns) == 0 ? double.NaN : radians ? Math.Tan(x) : double.TanPi(halfTurns),
                "asin" => radians ? Math.Asin(x) : double.AsinPi(x) * 180,
                "acos" => radians ? Math.Acos(x) : double.AcosPi(x) * 180,
                "atan" => radians ? Math.Atan(x) : double.AtanPi(x) * 180,
                "sinh" => Math.Sinh(x), "cosh" => Math.Cosh(x), "tanh" => Math.Tanh(x),
                "sqrt" => Math.Sqrt(x), "cbrt" => Math.Cbrt(x), "abs" => Math.Abs(x),
                "log" => Math.Log10(x), "ln" => Math.Log(x), "exp" => Math.Exp(x),
                _ => throw new FormatException()
            };
        }

        private static T Factorial(T value)
        {
            if (!T.IsInteger(value) || value < T.Zero || value > T.CreateChecked(170)) throw new ArithmeticException();
            var result = T.One;
            var count = int.CreateChecked(value);
            for (var n = 2; n <= count; n++) result *= T.CreateChecked(n);
            return result;
        }

        private static T Finite(T value) => T.IsFinite(value) ? value : throw new ArithmeticException();

        private bool Take(char symbol)
        {
            SkipSpace();
            if (Current != symbol) return false;
            _position++;
            return true;
        }

        private void SkipSpace()
        {
            while (char.IsWhiteSpace(Current)) _position++;
        }
    }
}
