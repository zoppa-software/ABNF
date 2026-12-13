using System.Numerics;

namespace Abnf;

/// <summary>繰り返し回数が指定された要素を表します。</summary>
/// <param name="Minimum">反復回数の下限。</param>
/// <param name="Maximum">反復回数の上限。上限を省略した場合は null。</param>
/// <param name="Element">繰り返す要素の式。</param>
public sealed record AbnfRepetition(BigInteger Minimum, BigInteger? Maximum, AbnfExpression Element) : AbnfExpression;
