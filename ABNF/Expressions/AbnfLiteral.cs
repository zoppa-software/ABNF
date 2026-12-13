namespace Abnf;

/// <summary>二重引用符で囲まれた文字列リテラルを表します。</summary>
/// <param name="Value">二重引用符で囲まれた部分の内容。</param>
/// <param name="IsCaseSensitive">%s で大文字と小文字を区別する場合は true、%i または接頭辞なしの場合は false。</param>
public sealed record AbnfLiteral(string Value, bool IsCaseSensitive) : AbnfExpression;
