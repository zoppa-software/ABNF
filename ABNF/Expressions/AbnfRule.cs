namespace Abnf;

/// <summary>ABNF の規則定義 1 件を表します。</summary>
/// <param name="Name">定義する規則の名前。</param>
/// <param name="IsIncremental">追加定義（=/）の場合は true、通常の定義（=）の場合は false。</param>
/// <param name="Expression">規則の右辺の式。</param>
public sealed record AbnfRule(string Name, bool IsIncremental, AbnfExpression Expression);
