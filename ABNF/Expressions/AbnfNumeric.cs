using System.Collections.ObjectModel;
using System.Numerics;

namespace Abnf;

/// <summary>単一の数値、数値の列、または両端を含む数値範囲を表します。</summary>
/// <param name="Radix">数値の基数。%b は 2、%d は 10、%x は 16。</param>
/// <param name="Values">単一の値または値の列。範囲の場合は始点だけを格納します。</param>
/// <param name="RangeEnd">範囲の終点。単一の値または値の列の場合は null。</param>
public sealed record AbnfNumeric(int Radix, IReadOnlyList<BigInteger> Values, BigInteger? RangeEnd) : AbnfExpression
{
    /// <summary>
    /// 文法パーサーが作った読み取り専用の値の列に、照合用のバイト列を保持する。
    /// </summary>
    /// <param name="values">パースされた数値の列。</param>
    internal sealed class ParsedValues(List<BigInteger> values) : ReadOnlyCollection<BigInteger>(values)
    {
        // 0～255 に収まらない値が 1 つでもあれば null。単一値や数値列としては入力に一致しない。
        internal byte[]? Bytes { get; } = ToBytes(values);

        /// <summary>
        /// パースされた数値の列をバイト列に変換します。
        /// </summary>
        /// <param name="values">パースされた数値の列。</param>
        /// <returns>バイト列。0～255 に収まらない値があれば null。</returns>
        private static byte[]? ToBytes(List<BigInteger> values)
        {
            var bytes = new byte[values.Count];

            // 各値をバイトに変換。0～255 に収まらない値があれば null を返す。
            for (var i = 0; i < values.Count; i++) {
                var value = values[i];
                if (value < byte.MinValue || value > byte.MaxValue)
                    return null;

                bytes[i] = (byte)value;
            }

            return bytes;
        }
    }
}
