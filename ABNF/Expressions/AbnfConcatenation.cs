namespace Abnf;

/// <summary>空白で区切られた要素の連結を表します。</summary>
/// <param name="Elements">連結する要素の式。</param>
public sealed record AbnfConcatenation(IReadOnlyList<AbnfExpression> Elements) : AbnfExpression;
