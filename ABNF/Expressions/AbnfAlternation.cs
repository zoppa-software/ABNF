namespace Abnf;

/// <summary>スラッシュで区切られた選択肢を表します。</summary>
/// <param name="Alternatives">入力順に並んだ選択肢の式。</param>
public sealed record AbnfAlternation(IReadOnlyList<AbnfExpression> Alternatives) : AbnfExpression;
