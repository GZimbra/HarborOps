using System.Text;

namespace ScriptDock.Infrastructure.Execution;

/// <summary>
/// Acumula texto com teto de memória. Guarda o início (metade do limite) e o fim (anel com a outra metade);
/// o meio é descartado. Script que imprime gigabytes não derruba o app nem infla o SQLite,
/// e o final da saída — onde costuma estar o erro — é preservado. Thread-safe.
/// </summary>
public sealed class BoundedTextBuffer
{
    private readonly object _gate = new();
    private readonly int _headCapacity;
    private readonly StringBuilder _head;
    private readonly char[] _tail;
    private int _tailStart;
    private int _tailCount;

    public BoundedTextBuffer(int maxChars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 2);
        _headCapacity = maxChars / 2;
        _head = new StringBuilder(Math.Min(_headCapacity, 64 * 1024));
        _tail = new char[maxChars - _headCapacity];
    }

    public long TotalChars { get; private set; }

    public bool IsTruncated
    {
        get { lock (_gate) return TotalChars > _headCapacity + _tail.Length; }
    }

    public void Append(ReadOnlySpan<char> text)
    {
        lock (_gate)
        {
            TotalChars += text.Length;

            var toHead = Math.Min(_headCapacity - _head.Length, text.Length);
            if (toHead > 0)
            {
                _head.Append(text[..toHead]);
                text = text[toHead..];
            }
            if (text.IsEmpty) return;

            // Só os últimos _tail.Length caracteres importam.
            if (text.Length >= _tail.Length)
            {
                text[^_tail.Length..].CopyTo(_tail);
                _tailStart = 0;
                _tailCount = _tail.Length;
                return;
            }

            foreach (var c in text)
            {
                var idx = (_tailStart + _tailCount) % _tail.Length;
                _tail[idx] = c;
                if (_tailCount < _tail.Length) _tailCount++;
                else _tailStart = (_tailStart + 1) % _tail.Length;
            }
        }
    }

    public override string ToString()
    {
        lock (_gate)
        {
            var sb = new StringBuilder(_head.Length + _tailCount + 80);
            sb.Append(_head);
            var omitted = TotalChars - _head.Length - _tailCount;
            if (omitted > 0)
                sb.Append($"\n\n[... {omitted:N0} caracteres omitidos (limite de saída) ...]\n\n");
            for (var i = 0; i < _tailCount; i++)
                sb.Append(_tail[(_tailStart + i) % _tail.Length]);
            return sb.ToString();
        }
    }
}
