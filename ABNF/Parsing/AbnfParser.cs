using System.Numerics;

namespace Abnf;

/// <summary>
/// ABNF 形式の入力を規則と式に分解するパーサーです。
/// </summary>
public sealed class AbnfParser
{
    /// <summary>
    /// グループと省略可能な要素を入れ子にできる深さの上限です。
    /// </summary>
    private const int MaximumNesting = 256;

    /// <summary>
    /// 解析対象の ABNF 形式の文字列を保持します。
    /// </summary>
    private readonly ParserSource _source;

    /// <summary>
    /// 現在の解析位置を保持します。
    /// </summary>
    private int _position;

    /// <summary>
    /// ABNF 形式の文字列を解析するパーサーを初期化します。
    /// </summary>
    /// <param name="source">解析する ABNF 形式の文字列。</param>
    private AbnfParser(string source)
    {
        _source = new ParserSource(source);
    }

    /// <summary>
    /// 現在の位置が入力の末尾かどうかを判定します。
    /// </summary>
    private bool AtEnd => _position == _source.Length;

    /// <summary>
    /// 現在の位置の文字を取得します。入力の末尾に達している場合は '\0' を返します。
    /// </summary>
    private char Current => AtEnd ? '\0' : _source[_position];

    /// <summary>
    /// ABNF 形式の文字列を解析し、規則のリストを返します。
    /// </summary>
    /// <param name="source">解析する ABNF 形式の文字列。</param>
    /// <returns>入力順に並んだ、読み取り専用の規則リスト。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> が <see langword="null"/> の場合。</exception>
    /// <exception cref="AbnfParseException">入力に構文エラーがある場合。</exception>
    public static IReadOnlyList<AbnfRule> Parse(string source)
    {
        // 入力が null の場合はエラー
        if (source is null) {
            throw new ArgumentNullException(nameof(source));
        }

        // ルールを読み取る
        return new AbnfParser(source).ReadRules();
    }

    /// <summary>
    /// 改行、またはセミコロンで始まるコメントとそれに続く改行を読み進めます。
    /// </summary>
    /// <returns>行末が消費された場合は true、それ以外は false。</returns>
    /// <exception cref="AbnfParseException">コメント内で水平空白と印字可能な ASCII 文字以外の文字に遭遇した場合。</exception>
    private bool ConsumeLineEnd()
    {
        // 改行または行末コメントを消費する
        if (!Take(';')) {
            return Take('\n');
        }

        // 行末コメントの内容を読み飛ばす
        while (IsHorizontalSpace(Current) || Current is >= '!' and <= '~') {
            _position++;
        }

        Require('\n');
        return true;
    }

    /// <summary>
    /// 現在の位置でのパースエラーを生成します。
    /// </summary>
    /// <param name="message">エラーメッセージ</param>
    /// <returns>生成された AbnfParseException</returns>
    private AbnfParseException Error(string message)
    {
        var line = 1;
        var column = 1;
        for (var index = 0; index < _position; index = _source.NextPosition(index)) {
            if (_source[index] == '\n') {
                line++;
                column = 1;
            }
            else {
                column++;
            }
        }

        return new AbnfParseException(message, line, column);
    }

    /// <summary>
    /// 指定した文字が ASCII の数字かどうかを判定します。
    /// </summary>
    /// <param name="value">判定する文字。</param>
    /// <returns>ASCII の数字であれば true、それ以外は false。</returns>
    private static bool IsAsciiDigit(char value) => value is >= '0' and <= '9';

    /// <summary>
    /// 指定した文字が ASCII の英字かどうかを判定します。
    /// </summary>
    /// <param name="value">判定する文字。</param>
    /// <returns>ASCII の英字であれば true、それ以外は false。</returns>
    private static bool IsAsciiLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    /// <summary>
    /// 指定した文字が ASCII の英字または数字かどうかを判定します。
    /// </summary>
    /// <param name="value">判定する文字。</param>
    /// <returns>ASCII の英字または数字であれば true、それ以外は false。</returns>
    private static bool IsAsciiLetterOrDigit(char value) => IsAsciiLetter(value) || IsAsciiDigit(value);

    /// <summary>
    /// 指定した文字が水平空白かどうかを判定します。
    /// </summary>
    /// <param name="value">判定する文字。</param>
    /// <returns>水平空白であれば true、それ以外は false。</returns>
    private static bool IsHorizontalSpace(char value) => value is ' ' or '\t';

    /// <summary>
    /// スラッシュで区切られた選択肢を読み取ります。各選択肢の中では、空白で区切られた要素が先に連結されます。
    /// </summary>
    /// <param name="depth">現在の入れ子の深さ。</param>
    /// <returns>選択肢が複数なら <see cref="AbnfAlternation"/>、1 つならその式。</returns>
    private AbnfExpression ReadAlternation(int depth)
    {
        // 最初の選択式を読み取る、次にスラッシュがなければそれを返す
        var first = ReadConcatenation(depth);
        if (Current != '/') {
            return first;
        }

        // スラッシュがある場合は、選択肢のリストを作成して追加していく
        var alternatives = new List<AbnfExpression> { first };

        // スラッシュで区切られた選択肢を順に読み取る
        while (Take('/')) {
            SkipWhitespace();
            alternatives.Add(ReadConcatenation(depth));
        }

        // すべての選択肢を読み取った後、選択肢のリストを返す
        return new AbnfAlternation(alternatives.AsReadOnly());
    }

    /// <summary>
    /// 空白で区切られた要素の連結（concatenation）を読み取ります。
    /// </summary>
    /// <param name="depth">現在の入れ子の深さ。</param>
    /// <returns>要素が複数なら連結式、1 つならその式。</returns>
    private AbnfExpression ReadConcatenation(int depth)
    {
        // 最初の反復式を読み取る
        var first = ReadRepetition(depth);

        // 空白をスキップし、次に反復が続くか確認
        if (!SkipWhitespace() || !StartsRepetition()) {
            return first;
        }

        // 反復が続く場合は、要素のリストを作成して追加していく
        var elements = new List<AbnfExpression> { first };
        do {
            elements.Add(ReadRepetition(depth));
        } while (SkipWhitespace() && StartsRepetition());

        // すべての反復要素を読み取った後、連結式を返す
        return new AbnfConcatenation(elements.AsReadOnly());
    }

    /// <summary>
    /// 指定した文字で囲まれたテキストを読み取ります。
    /// </summary>
    /// <param name="opening">開始文字</param>
    /// <param name="closing">終了文字</param>
    /// <returns>区切り文字を除いたテキスト。</returns>
    private string ReadDelimited(char opening, char closing)
    {
        Require(opening);

        // 開始文字を確認した後、囲まれたテキストの開始位置を記録
        var start = _position;
        while (Current != closing) {
            if (Current is < ' ' or > '~') {
                throw Error(ExceptionMessages.Format("ExpectedPrintableCharacterOrClosing", closing));
            }
            _position++;
        }

        // 終了文字に到達したら、その直前までのテキストを取得
        var value = _source.ReadText(start, _position);
        _position++;
        return value;
    }

    /// <summary>
    /// 現在の位置から要素（element）を読み取ります。
    /// </summary>
    /// <param name="depth">現在の入れ子の深さ。</param>
    /// <returns>読み取られた要素の表現。</returns>
    private AbnfExpression ReadElement(int depth)
    {
        switch (Current) {
            case '(':
            case '[':
                // '(' または '[' で始まるグループまたはオプションを読み取る
                if (depth >= MaximumNesting) {
                    throw Error(ExceptionMessages.Get("ExcessiveNesting"));
                }

                // グループかオプションかを判定し、開始文字を消費して空白をスキップ
                var isGroup = (Current == '(');
                _position++;
                SkipWhitespace();

                // グループまたはオプションの内容を読み取る
                var expression = ReadAlternation(depth + 1);
                Require(isGroup ? ')' : ']');

                // グループまたはオプションの式を返す
                return isGroup ? new AbnfGroup(expression) : new AbnfOption(expression);

            case '"':
                // ダブルクォートで囲まれたリテラルを読み取る
                return new AbnfLiteral(ReadDelimited('"', '"'), false);

            case '<':
                // 山括弧で囲まれたプローズを読み取る
                return new AbnfProse(ReadDelimited('<', '>'));

            case '%':
                // '%' で始まる数値または文字列の接頭辞を読み取る
                _position++;
                var prefix = char.ToLowerInvariant(Current);
                if (prefix is not ('i' or 's' or 'b' or 'd' or 'x')) {
                    throw Error(ExceptionMessages.Get("ExpectedValuePrefix"));
                }

                // 接頭辞に応じて適切な読み取り処理を行う
                _position++;
                return prefix switch {
                    'i' or 's' => new AbnfLiteral(ReadDelimited('"', '"'), prefix == 's'),
                    'b' => ReadNumeric(2),
                    'd' => ReadNumeric(10),
                    _ => ReadNumeric(16)
                };

            default:
                // デフォルトでは参照を読み取る
                return (AbnfExpression)new AbnfReference(ReadName());
        }
    }

    /// <summary>
    /// ASCII の英字で始まり、以降に ASCII の英数字またはハイフンが続く規則名を読み取ります。
    /// </summary>
    /// <returns>読み取った名前。</returns>
    private string ReadName()
    {
        var start = _position;

        // 規則名が ASCII の英字で始まることを確認
        if (!IsAsciiLetter(Current)) {
            throw Error(ExceptionMessages.Get("ExpectedRuleNameOrElement"));
        }
        _position++;

        // 続く文字が ASCII の英数字またはハイフンである限り読み進める
        while (IsAsciiLetterOrDigit(Current) || Current == '-') {
            _position++;
        }

        // 規則名の終端位置を記録
        return _source.ReadText(start, _position).ToString();
    }

    /// <summary>
    /// 指定した基数で有効な数字を 1 文字以上読み取り、値に変換します。
    /// </summary>
    /// <param name="radix">数値の基数。</param>
    private BigInteger ReadNumber(int radix)
    {
        // 指定した基数で有効な数字を 1 文字以上読み取る
        var start = _position;

        // 数値の開始位置を記録
        var value = BigInteger.Zero;
        while (true) {
            var digit = Current switch {
                >= '0' and <= '9' => Current - '0',
                >= 'a' and <= 'f' => Current - 'a' + 10,
                >= 'A' and <= 'F' => Current - 'A' + 10,
                _ => -1
            };
            if (digit < 0 || digit >= radix) {
                break;
            }

            // 数値を基数に従って計算
            value = value * radix + digit;
            _position++;
        }

        // 数値が 1 文字も読み取られなかった場合はエラー
        if (_position == start) {
            throw Error(ExceptionMessages.Format("ExpectedDigit", radix));
        }

        return value;
    }

    /// <summary>
    /// 基数の接頭辞に続く単一の値、ドット区切りの値列、またはハイフンで区切られた範囲を読み取ります。
    /// </summary>
    /// <param name="radix">数値の基数。</param>
    private AbnfNumeric ReadNumeric(int radix)
    {
        // 基数に従って最初の数値を読み取る
        var first = ReadNumber(radix);
        var values = new List<BigInteger> { first };

        BigInteger? rangeEnd = null;
        if (Take('-')) {
            // ハイフンで区切られた範囲を読み取る
            rangeEnd = ReadNumber(radix);
            if (rangeEnd < first) {
                throw Error(ExceptionMessages.Get("InvalidNumericRange"));
            }
        }
        else {
            // ドット区切りの値列を読み取る
            while (Take('.')) {
                values.Add(ReadNumber(radix));
            }
        }

        // ここまでで、最初の数値、範囲の終点、または値列が読み取られた状態
        return new AbnfNumeric(radix, new AbnfNumeric.ParsedValues(values), rangeEnd);
    }

    /// <summary>
    /// 現在の位置から反復（repetition）を読み取ります。
    /// </summary>
    /// <param name="depth">現在の入れ子の深さ。</param>
    /// <returns>反復回数の指定があれば反復式、省略されていれば要素の式。</returns>
    private AbnfExpression ReadRepetition(int depth)
    {
        // '*' の前の回数を省略すると、下限は 0 になります。
        var hasMinimum = IsAsciiDigit(Current);

        // 最小回数を読み取るかどうか判定
        var minimum = hasMinimum ? ReadNumber(10) : BigInteger.Zero;

        if (Take('*')) {
            // '*' の後に最大値を読み取ります。数字がなければ最大値は無制限です。
            BigInteger? maximum = IsAsciiDigit(Current) ? ReadNumber(10) : null;
            if (maximum < minimum) {
                throw Error(ExceptionMessages.Get("InvalidRepetitionBounds"));
            }
            // '*' があり、最大回数が妥当なら反復式を返す
            return new AbnfRepetition(minimum, maximum, ReadElement(depth));
        }

        // '*' なしで回数だけを指定した場合は、その回数を下限と上限の両方に使います。
        var element = ReadElement(depth);
        return hasMinimum ? (AbnfExpression)new AbnfRepetition(minimum, minimum, element) : element;
    }

    /// <summary>
    /// ABNF 形式の文字列から規則のリストを読み取ります。
    /// </summary>
    /// <returns>入力順に並んだ、読み取り専用の規則リスト。</returns>
    private IReadOnlyList<AbnfRule> ReadRules()
    {
        // 読み取り終了ならばエラー
        if (AtEnd) {
            throw Error(ExceptionMessages.Get("EmptySource"));
        }

        var rules = new List<AbnfRule>();
        while (!AtEnd) {
            var lineStart = _position;

            // 空行やコメントだけの行では、行頭の水平空白を許容します。
            while (IsHorizontalSpace(Current)) {
                _position++;
            }

            // 行末の改行を消費できれば、空行またはコメントだけの行としてスキップします。
            if (ConsumeLineEnd()) {
                continue;
            }

            // 規則名の前には水平空白を許容しません。
            if (_position != lineStart) {
                throw Error(ExceptionMessages.Get("RuleMustStartAtLineBeginning"));
            }

            // 規則名を読み取る
            var name = ReadName();

            // 規則名の後の空白をスキップ
            SkipWhitespace();

            // '=' の直後に '/' があれば、既存の規則に選択肢を追加する定義（=/）として記録します。
            Require('=');
            var incremental = Take('/');

            // 空白をスキップ
            SkipWhitespace();

            // 式を読み取る
            var expression = ReadAlternation(0);
            if (!ConsumeLineEnd()) {
                throw Error(ExceptionMessages.Get("RuleRequiresLineEnding"));
            }

            // 読み取った規則をリストに追加
            rules.Add(new AbnfRule(name, incremental, expression));
        }

        return rules.AsReadOnly();
    }

    /// <summary>
    /// 指定した文字が現在の位置に存在することを要求します。存在しない場合はパースエラーをスローします。
    /// </summary>
    /// <param name="expected">要求する文字。</param>
    private void Require(char expected)
    {
        if (!Take(expected)) {
            throw Error(expected == '\n'
                ? ExceptionMessages.Get("ExpectedLineFeed")
                : ExceptionMessages.Format("ExpectedCharacter", expected));
        }
    }

    /// <summary>
    /// 水平空白を読み飛ばします。次の行が水平空白で始まる場合は、改行や行末コメントを越えて読み進めます。
    /// </summary>
    /// <returns>読み取り位置が進んだ場合は true、それ以外は false。</returns>
    private bool SkipWhitespace()
    {
        var start = _position;  

        while (!AtEnd) {
            // 水平空白を読み飛ばす
            if (IsHorizontalSpace(Current)) {
                _position++;
                continue;
            }

            // 行末コメントや改行を読み飛ばす
            var beforeLineEnd = _position;
            if (!ConsumeLineEnd()) {
                break;
            }

            // 続く文字が水平空白でない場合は、継続行がないと判断
            if (!IsHorizontalSpace(Current)) {
                // 継続行の字下げがないときは、呼び出し元で行末を処理できるよう改行またはコメントの直前に戻します。
                _position = beforeLineEnd;
                break;
            }
        }

        return _position != start;
    }

    /// <summary>
    /// 現在の文字から、回数指定付きまたは回数指定なしの要素を読み始められるかを判定します。
    /// </summary>
    /// <returns>回数指定または要素の開始文字なら true、それ以外は false。</returns>
    private bool StartsRepetition() =>
        IsAsciiLetterOrDigit(Current) || Current is '*' or '(' or '[' or '<' or '%' or '"';

    /// <summary>
    /// 現在の位置の文字が指定した文字と一致する場合に消費します。
    /// </summary>
    /// <param name="expected">消費を試みる文字。</param>
    /// <returns>文字が一致して消費された場合は true、それ以外は false。</returns>
    private bool Take(char expected)
    {
        if (AtEnd || Current != expected) {
            return false;
        }

        _position = _source.NextPosition(_position);
        return true;
    }

    /// <summary>
    /// 元の文字列のインデックスを保持し、CRLF を解析時に 1 文字の LF として扱います。
    /// </summary>
    /// <param name="text">入力テキスト</param>
    /// <remarks>
    /// 空でない入力の末尾に LF がなければ、解析時に LF を 1 文字補います。
    /// </remarks>
    private sealed class ParserSource(string text)
    {
        /// <summary>
        /// 元の文字列の長さに、末尾に補う LF があればその 1 文字分を加えた値を取得します。
        /// </summary>
        public int Length {
            get;
        } =
            text.Length == 0 || text[text.Length - 1] == '\n' ?
            text.Length :
            text.Length + 1;

        /// <summary>
        /// 指定した位置の文字を取得します。CRLF の先頭と末尾に補った改行の位置では LF を返します。
        /// </summary>
        /// <param name="position">取得する文字の位置</param>
        /// <returns>指定した位置の文字</returns>
        public char this[int position] =>
            position == text.Length || IsCrLf(position) ? '\n' : text[position];

        /// <summary>
        /// 指定した位置の次の文字の位置を取得します。CRLF の場合は 2 文字進みます。
        /// </summary>
        /// <param name="position">現在の位置</param>
        /// <returns>次の文字の位置</returns>
        public int NextPosition(int position) => position + (IsCrLf(position) ? 2 : 1);

        /// <summary>
        /// 指定した範囲のテキストを取得します。
        /// </summary>
        /// <param name="start">開始位置</param>
        /// <param name="end">取得範囲に含めない終了位置。</param>
        /// <returns>指定した範囲のテキスト</returns>
        public string ReadText(int start, int end) => text.Substring(start, end - start);

        /// <summary>
        /// 指定した位置が CRLF の先頭かどうかを判定します。
        /// </summary>
        /// <param name="position">判定する位置</param>
        /// <returns>CRLF の先頭であれば true、それ以外は false</returns>
        private bool IsCrLf(int position) =>
            position < text.Length - 1 && text[position] == '\r' && text[position + 1] == '\n';
    }
}
