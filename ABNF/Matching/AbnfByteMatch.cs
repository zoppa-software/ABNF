using System.Runtime.InteropServices;
using System.Text;

namespace Abnf;

/// <summary>バイト列に一致した規則と、その入力範囲を表します。</summary>
public sealed class AbnfByteMatch
{
    /// <summary>照合の対象となった入力全体のバイト列を取得します。</summary>
    public ReadOnlyMemory<byte> Source { get; }

    /// <summary>文法で規則を定義したときの名前を取得します。</summary>
    public string RuleName { get; }

    /// <summary>入力先頭を 0 とした、一致開始位置のバイト単位のオフセットを取得します。</summary>
    public int Offset { get; }

    /// <summary>一致したバイト数を取得します。</summary>
    public int Length { get; }

    /// <summary>この規則から直接参照した規則の一致結果を、照合した順に取得します。</summary>
    /// <remarks>入力を進めずに反復の最小回数を満たすために使った一致結果は省略されます。</remarks>
    public IReadOnlyList<AbnfByteMatch> Children { get; }

    /// <summary>指定した入力と一致範囲から、規則の一致結果を初期化します。</summary>
    /// <param name="source">照合の対象となった入力全体のバイト列。</param>
    /// <param name="ruleName">一致した規則の名前。</param>
    /// <param name="offset">入力先頭から一致開始位置までのバイト数。</param>
    /// <param name="length">一致したバイト数。</param>
    /// <param name="children">直接参照した規則の一致結果を照合した順に並べた一覧。</param>
    public AbnfByteMatch(ReadOnlyMemory<byte> source, string ruleName, int offset, int length, IReadOnlyList<AbnfByteMatch> children)
    {
        Source = source;
        RuleName = ruleName;
        Offset = offset;
        Length = length;
        Children = children;
    }

    /// <summary>一致結果をツリー形式の文字列で返します。</summary>
    /// <returns>先頭のインデントを付けずに整形したツリー。</returns>
    public override string ToString()
    {
        return ToTreeString();
    }

    /// <summary>規則名、一致したバイト範囲、一致内容をツリー形式に整形します。</summary>
    /// <param name="indent">この一致結果の行頭に付けるインデント。子の階層ごとに空白 2 つが追加されます。</param>
    /// <returns>開始位置を含み終了位置を含まないバイト範囲と、UTF-8 としてデコードした一致内容を含むツリー。</returns>
    public string ToTreeString(string indent = "")
    {
        var sb = new StringBuilder();

        // ツリー形式での出力のためのスタックを初期化します。
        var pending = new Stack<(AbnfByteMatch Match, int Indentation)>();
        pending.Push((this, 0));

        while (pending.Count > 0) {
            // スタックから一致結果を取り出し、ツリー形式で出力します。
            var (match, indentation) = pending.Pop();

            // 一致結果のバイト範囲を取得し、UTF-8 としてデコードします。
            var bytes = match.Source.Slice(match.Offset, match.Length);
            var content = MemoryMarshal.TryGetArray(bytes, out var segment) && segment.Array is { } array
                ? Encoding.UTF8.GetString(array, segment.Offset, segment.Count)
                : Encoding.UTF8.GetString(bytes.ToArray());

            // ツリー形式での出力のために、インデント付きで一致結果を追加します。
            sb.Append(indent).Append(' ', indentation).Append(match.RuleName)
                .Append(" [").Append(match.Offset).Append(", ").Append(match.Offset + match.Length)
                .Append(") ").AppendLine(content);

            // 逆順で積み、元の照合順で子規則を出力します。
            for (var index = match.Children.Count - 1; index >= 0; index--) {
                pending.Push((match.Children[index], indentation + 2));
            }
        }
        return sb.ToString();
    }
}
