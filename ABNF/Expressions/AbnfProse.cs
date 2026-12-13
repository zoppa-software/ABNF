namespace Abnf;

/// <summary>山括弧で囲まれた自由記述を表します。</summary>
/// <param name="Value">山括弧の内側のテキスト。</param>
public sealed record AbnfProse(string Value) : AbnfExpression;
