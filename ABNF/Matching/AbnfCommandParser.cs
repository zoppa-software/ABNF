using System.Text;

namespace Abnf;

/// <summary>
/// ABNF 形式で定義された規則に従ってコマンドライン引数を解析します。
/// </summary>
public sealed class AbnfCommandParser
{
    /// <summary>
    /// 指定した ABNF 文法の開始規則に従ってコマンドライン引数を解析します。
    /// </summary>
    /// <param name="ruleString">ABNF 形式で記述した文法。</param>
    /// <param name="ruleName">開始規則の名前。</param>
    /// <param name="args">解析するコマンドライン引数。</param>
    /// <returns>入力全体が一致した場合は <see cref="AbnfByteMatch"/>、一致しない場合は <see langword="null"/>。</returns>
    public static AbnfByteMatch? Parse(string ruleString, string ruleName, IEnumerable<string> args)
    {
        // ABNF 文法を解析して規則の一覧を取得します。
        var rules = AbnfParser.Parse(ruleString);

        // 引数を NUL 文字で連結し、UTF-8 のバイト列に変換します。
        var input = Encoding.UTF8.GetBytes(string.Join("\0", args));

        // 解析した規則でバイト列パーサーを初期化します。
        var parser = new AbnfByteParser(rules);
        return parser.Parse(ruleName, input);
    }
}
