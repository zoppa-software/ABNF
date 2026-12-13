namespace Abnf;

/// <summary>規則名による参照を表します。</summary>
/// <param name="Name">参照先の規則名。</param>
public sealed record AbnfReference(string Name) : AbnfExpression;
