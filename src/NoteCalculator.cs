using System.Globalization;

namespace PaperTodo;

internal sealed class NoteCalculator(string input)
{
    private int _position;

    internal static bool TryCalculate(string text, out string answer)
    {
        answer = "";
        if (string.IsNullOrWhiteSpace(text) || text.Length > 192) return false;
        try
        {
            var parser = new NoteCalculator(text.Replace('×', '*').Replace('÷', '/').Replace('−', '-').Replace('（', '(').Replace('）', ')'));
            var value = parser.Sum();
            parser.SkipSpace();
            if (parser._position != text.Length) return false;
            answer = value.ToString("0.############################", CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArithmeticException) { return false; }
    }

    private decimal Sum()
    {
        var value = Product();
        while (true)
        {
            if (Take('+')) value += Product();
            else if (Take('-')) value -= Product();
            else return value;
        }
    }

    private decimal Product()
    {
        var value = Factor();
        while (true)
        {
            if (Take('*')) value *= Factor();
            else if (Take('/')) value /= Factor();
            else return value;
        }
    }

    private decimal Factor()
    {
        if (Take('-')) return -Factor();
        if (Take('+')) return Factor();
        decimal value;
        if (Take('('))
        {
            value = Sum();
            if (!Take(')')) throw new FormatException();
        }
        else
        {
            var start = _position;
            while (_position < input.Length && (char.IsAsciiDigit(input[_position]) || input[_position] == '.')) _position++;
            value = decimal.Parse(input.AsSpan(start, _position - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
        return Take('%') ? value / 100 : value;
    }

    private bool Take(char ch)
    {
        SkipSpace();
        if (_position == input.Length || input[_position] != ch) return false;
        _position++;
        return true;
    }

    private void SkipSpace()
    {
        while (_position < input.Length && char.IsWhiteSpace(input[_position])) _position++;
    }
}
