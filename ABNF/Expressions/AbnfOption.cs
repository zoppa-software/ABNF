namespace Abnf;

/// <summary>角括弧で囲まれた省略可能な要素を表します。</summary>
/// <param name="Expression">省略可能な式。</param>
public sealed record AbnfOption(AbnfExpression Expression) : AbnfExpression;
