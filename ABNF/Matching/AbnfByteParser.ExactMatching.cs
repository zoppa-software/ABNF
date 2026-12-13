namespace Abnf;

public sealed partial class AbnfByteParser
{
    private sealed partial class MatchSession
    {
        private bool TryMatchExactRoot(Rule root, out AbnfByteMatch? match)
        {
            match = null;
            var rule = root;
            List<Rule>? aliases = null;
            HashSet<Rule>? visited = null;
            while (rule.Alternatives.Count == 1 && UnwrapGroup(rule.Alternatives[0]) is AbnfReference reference) {
                visited ??= [];
                if (!visited.Add(rule) || !_rules.TryGetValue(reference.Name, out var target))
                    return false;
                (aliases ??= []).Add(rule);
                rule = target;
            }

            if (!TryMatchRequiredSequence(rule, out match)
                && (GetBoundedRepetition(rule) is not { } repetition
                    || !TryMatchBoundedRange(rule, repetition, 0, _source.Length, out match)))
                return false;

            if (match is not null && aliases is not null) {
                for (var index = aliases.Count - 1; index >= 0; index--) {
                    match = new AbnfByteMatch(_source, aliases[index].Name, 0, _source.Length,
                        Array.AsReadOnly(new[] { match }));
                }
            }
            return true;
        }

        private bool TryMatchRequiredSequence(Rule root, out AbnfByteMatch? match)
        {
            match = null;
            if (GetFixedRightRecursion(root) is { } direct) {
                match = MatchFixedRightRecursion(root, direct, _source.Length);
                return true;
            }

            // 前後の固定幅要素から、再帰規則が一致すべき範囲を決めます。
            if (root.Alternatives.Count != 1
                || UnwrapGroup(root.Alternatives[0]) is not AbnfConcatenation sequence)
                return false;

            if (TryMatchSeparatedBoundedFields(root, sequence, out match))
                return true;

            if (FindSequenceField(root, sequence) is not { } field)
                return false;

            if (field.Recursion is { } right && field.Index == 0 && sequence.Elements.Count == 2
                && TryMatchVariableRightSuffix(root, field.Rule, right, sequence.Elements[1], out match))
                return true;

            var parts = new FixedChoice[sequence.Elements.Count];
            var start = 0;
            var end = _source.Length;
            var fits = true;
            for (var index = 0; index < parts.Length; index++) {
                if (index == field.Index)
                    continue;
                if (GetFixedChoice(sequence.Elements[index]) is not { } choice)
                    return false;

                parts[index] = choice;
                var width = choice.Terminal.Width;
                if (width > end - start) {
                    fits = false;
                    continue;
                }
                if (index < field.Index)
                    start += width;
                else
                    end -= width;
            }

            if (!fits)
                return field.Recursion is not null;

            AbnfByteMatch? fieldMatch;
            if (field.Recursion is { } fixedShape) {
                fieldMatch = MatchFixedRightRecursion(field.Rule, fixedShape, end, start);
            }
            else if (field.Repetition is not { } repetition || !TryMatchBoundedRange(field.Rule, repetition, start, end, out fieldMatch, parts)) {
                return false;
            }

            // 空の任意要素は、規則を参照する経路より先に選ばれます。
            var omitField = field.IsOptional && start == end;
            if (fieldMatch is null && !omitField)
                return true;

            var offset = 0;
            List<AbnfByteMatch> children = [];
            for (var index = 0; index < parts.Length; index++) {
                if (index == field.Index) {
                    if (!omitField && fieldMatch is { } included) {
                        if (field.IsInline)
                            children.AddRange(included.Children);
                        else
                            children.Add(included);
                    }
                    offset = end;
                }
                else {
                    var (terminal, referenced) = parts[index];
                    if (!MatchesFixedTerminal(terminal, offset))
                        return true;
                    if (referenced is not null) {
                        children.Add(new AbnfByteMatch(_source, referenced.Name, offset, terminal.Width,
                            Array.Empty<AbnfByteMatch>()));
                    }
                    offset += terminal.Width;
                }
            }

            match = new AbnfByteMatch(_source, root.Name, 0, _source.Length, children.AsReadOnly());
            return true;
        }

        private SequenceField? FindSequenceField(Rule root, AbnfConcatenation sequence)
        {
            for (var index = 0; index < sequence.Elements.Count; index++) {
                var element = UnwrapGroup(sequence.Elements[index]);
                var optional = element is AbnfOption;
                if (element is AbnfOption option)
                    element = UnwrapGroup(option.Expression);

                if (element is AbnfRepetition { Maximum: not null } inline)
                    return new SequenceField(index, root, inline, null, IsInline: true, IsOptional: optional);

                if (element is not AbnfReference reference || !_rules.TryGetValue(reference.Name, out var rule))
                    continue;

                var recursion = optional ? null : GetFixedRightRecursion(rule);
                var repetition = GetBoundedRepetition(rule);
                if (recursion is not null || repetition is not null)
                    return new SequenceField(index, rule, repetition, recursion, IsInline: false, IsOptional: optional);
            }

            return null;
        }

        private bool TryMatchSeparatedBoundedFields(Rule root, AbnfConcatenation sequence, out AbnfByteMatch? match)
        {
            match = null;
            if (sequence.Elements.Count != 4
                || GetBoundedField(sequence.Elements[0]) is not { } first
                || GetFixedChoice(sequence.Elements[1]) is not { Terminal.Width: 1 } separator
                || GetBoundedField(sequence.Elements[2]) is not { } second
                || GetFixedTerminal(sequence.Elements[3]) is not { } suffix)
                return false;

            var end = _source.Length - suffix.Width;
            var boundary = -1;
            for (var index = 0; index < end; index++) {
                if (!MatchesFixedTerminal(separator.Terminal, index))
                    continue;
                if (boundary >= 0)
                    return false;
                boundary = index;
            }

            if (boundary < 0 || !StopsAtSeparator(first.Repetition.Element, boundary))
                return false;

            // 区切りを越えないフィールドは、参照先の照合状態を互いに共有しません。
            var left = new MatchSession(_rules, _source);
            var right = new MatchSession(_rules, _source);
            if (!left.TryMatchBoundedRange(first.Rule, first.Repetition, 0, boundary, out var firstMatch)
                || !right.TryMatchBoundedRange(second.Rule, second.Repetition, boundary + 1, end, out var secondMatch))
                return false;

            if (firstMatch is not null && secondMatch is not null && MatchesFixedTerminal(suffix, end)) {
                IReadOnlyList<AbnfByteMatch> children = separator.Rule is { } separatorRule
                    ? Array.AsReadOnly(new[] {
                        firstMatch,
                        new AbnfByteMatch(_source, separatorRule.Name, boundary, separator.Terminal.Width,
                            Array.Empty<AbnfByteMatch>()),
                        secondMatch
                    })
                    : Array.AsReadOnly(new[] { firstMatch, secondMatch });
                match = new AbnfByteMatch(_source, root.Name, 0, _source.Length, children);
            }

            return true;
        }

        private (Rule Rule, AbnfRepetition Repetition)? GetBoundedField(AbnfExpression expression) =>
            UnwrapGroup(expression) is AbnfReference reference
            && _rules.TryGetValue(reference.Name, out var rule) && GetBoundedRepetition(rule) is { } repetition
                ? (rule, repetition) : null;

        private bool StopsAtSeparator(AbnfExpression expression, int boundary)
        {
            var element = UnwrapGroup(expression);
            IReadOnlyList<AbnfExpression> choices = element is AbnfAlternation alternation ? alternation.Alternatives : [element];
            foreach (var choice in choices) {
                if (GetFixedChoice(choice) is not { } fixedChoice)
                    return false;

                var terminal = fixedChoice.Terminal;
                for (var offset = Math.Max(0, boundary - terminal.Width + 1); offset <= boundary; offset++) {
                    if (terminal.Width <= _source.Length - offset && MatchesFixedTerminal(terminal, offset))
                        return false;
                }
            }
            return true;
        }

        private bool TryMatchVariableRightSuffix(
            Rule root, Rule field, (FixedTerminal Prefix, FixedTerminal Ending) shape,
            AbnfExpression suffix, out AbnfByteMatch? match)
        {
            match = null;
            if (UnwrapGroup(suffix) is not AbnfReference reference
                || !_rules.TryGetValue(reference.Name, out var rule) || rule.Alternatives.Count != 1
                || UnwrapGroup(rule.Alternatives[0]) is not AbnfAlternation alternation)
                return false;

            var boundary = -1;
            foreach (var alternative in alternation.Alternatives) {
                if (GetFixedTerminal(alternative) is not { } terminal)
                    return false;

                var offset = _source.Length - terminal.Width;
                if (offset < 0 || !MatchesFixedTerminal(terminal, offset))
                    continue;

                var terminalOffset = offset - shape.Ending.Width;
                if (terminalOffset < 0 || terminalOffset % shape.Prefix.Width != 0
                    || !MatchesFixedTerminal(shape.Ending, terminalOffset))
                    continue;

                // 右再帰は浅い一致から返り、終端式だけの後続規則もその順で評価されます。
                if (boundary < 0 || offset < boundary)
                    boundary = offset;
            }

            if (boundary >= 0 && MatchFixedRightRecursion(field, shape, boundary) is { } fieldMatch) {
                var suffixMatch = new AbnfByteMatch(_source, rule.Name, boundary, _source.Length - boundary,
                    Array.Empty<AbnfByteMatch>());
                match = new AbnfByteMatch(_source, root.Name, 0, _source.Length,
                    Array.AsReadOnly(new[] { fieldMatch, suffixMatch }));
            }
            return true;
        }

        private (FixedTerminal Prefix, FixedTerminal Ending)? GetFixedRightRecursion(Rule rule)
        {
            if (rule.Alternatives.Count != 1
                || UnwrapGroup(rule.Alternatives[0]) is not AbnfAlternation { Alternatives.Count: 2 } alternation)
                return null;

            var first = UnwrapGroup(alternation.Alternatives[0]);
            var second = UnwrapGroup(alternation.Alternatives[1]);
            if (GetFixedTerminal(first) is not null)
                (first, second) = (second, first);

            if (first is AbnfConcatenation { Elements.Count: 2 } sequence
                && GetFixedTerminal(sequence.Elements[0]) is { Width: > 0 } prefix
                && UnwrapGroup(sequence.Elements[1]) is AbnfReference reference
                && _rules.TryGetValue(reference.Name, out var target) && ReferenceEquals(target, rule)
                && GetFixedTerminal(second) is { } ending)
                return (prefix, ending);

            return null;
        }

        private static FixedTerminal? GetFixedTerminal(AbnfExpression expression) => UnwrapGroup(expression) switch
        {
            AbnfLiteral literal => new FixedTerminal(literal, literal.Value.Length),
            AbnfNumeric { Values: AbnfNumeric.ParsedValues } numeric =>
                new FixedTerminal(numeric, numeric.RangeEnd is null ? numeric.Values.Count : 1),
            _ => null
        };

        private FixedChoice? GetFixedChoice(AbnfExpression expression)
        {
            expression = UnwrapGroup(expression);
            Rule? referenced = null;
            if (expression is AbnfReference reference) {
                if (!_rules.TryGetValue(reference.Name, out referenced) || referenced.Alternatives.Count != 1)
                    return null;
                expression = referenced.Alternatives[0];
            }

            return GetFixedTerminal(expression) is { } terminal ? new FixedChoice(terminal, referenced) : null;
        }

        private bool MatchesFixedTerminal(FixedTerminal terminal, int offset) =>
            terminal.Expression is AbnfLiteral literal
                ? MatchesLiteral(literal, offset)
                : MatchNumeric((AbnfNumeric)terminal.Expression, offset).Length > 0;

        /// <summary>入力全体に一致する再帰の深さが一意に決まる場合は、その経路だけを構築します。</summary>
        private AbnfByteMatch? MatchFixedRightRecursion(Rule rule, (FixedTerminal Prefix, FixedTerminal Ending) shape, int end, int start = 0)
        {
            var terminalOffset = end - shape.Ending.Width;
            var width = shape.Prefix.Width;
            if (terminalOffset < start || (terminalOffset - start) % width != 0 || !MatchesFixedTerminal(shape.Ending, terminalOffset))
                return null;

            for (var offset = start; offset < terminalOffset; offset += width) {
                if (!MatchesFixedTerminal(shape.Prefix, offset))
                    return null;
            }

            var match = new AbnfByteMatch(_source, rule.Name, terminalOffset, shape.Ending.Width, Array.Empty<AbnfByteMatch>());
            for (var offset = terminalOffset - width; offset >= start; offset -= width)
                match = new AbnfByteMatch(_source, rule.Name, offset, end - offset, Array.AsReadOnly(new[] { match }));
            return match;
        }

        private static AbnfRepetition? GetBoundedRepetition(Rule rule) =>
            rule.Alternatives.Count == 1 && UnwrapGroup(rule.Alternatives[0]) is AbnfRepetition { Maximum: not null } repetition
                ? repetition : null;

        private bool TryMatchBoundedRange(
            Rule root, AbnfRepetition repetition, int start, int end,
            out AbnfByteMatch? match, FixedChoice[]? surrounding = null)
        {
            match = null;
            var maximum = repetition.Maximum!.Value;
            var length = end - start;
            var element = UnwrapGroup(repetition.Element);
            IReadOnlyList<AbnfExpression> choices = element is AbnfAlternation alternation ? alternation.Alternatives : [element];
            FixedTerminal widest = default;
            Rule? widestRule = null;
            var unique = false;
            var hasReferences = false;
            var fixedChoices = new FixedChoice[choices.Count];
            for (var index = 0; index < choices.Count; index++) {
                if (GetFixedChoice(choices[index]) is not { } choice)
                    return false;
                fixedChoices[index] = choice;
                var (terminal, referenced) = choice;
                hasReferences |= referenced is not null;
                // 前後の式と反復が同じ規則状態を共有し得る場合は、通常の評価順を使います。
                if (referenced is not null && surrounding is not null
                    && surrounding.Any(part => ReferenceEquals(part.Rule, referenced)))
                    return false;

                if (terminal.Width > widest.Width) {
                    widest = terminal;
                    widestRule = referenced;
                    unique = true;
                }
                else if (terminal.Width == widest.Width) {
                    unique = false;
                }
            }

            if (widest.Width == 0 || repetition.Minimum > maximum)
                return false;

            var maximumLength = maximum * widest.Width;
            if (maximumLength < length)
                return true;
            if (unique && maximumLength == length) {
                // 入力長が上限に達する場合、すべての反復で最長の選択肢を使う経路だけが一致します。
                match = MatchSaturatedRepetition(root, widest, widestRule, start, end);
                return true;
            }
            if (hasReferences) {
                if (fixedChoices.Any(choice => choice.Terminal.Width == 0))
                    return false;

                match = MatchBoundedRangeWithReferences(root, repetition, fixedChoices, widest.Width, start, end);
                return true;
            }

            // 終端式だけの開始規則では、末尾に届かない候補を反復の途中で省けます。
            foreach (var path in MatchBoundedOrDependentRepetition(
                repetition, start, new RuleState(root, start), stable: true, maximumElementWidth: widest.Width, requiredEnd: end)) {
                if (path.End == end) {
                    match = new AbnfByteMatch(_source, root.Name, start, end - start, Array.Empty<AbnfByteMatch>());
                    break;
                }
            }
            return true;
        }

        private AbnfByteMatch? MatchBoundedRangeWithReferences(
            Rule rule, AbnfRepetition repetition, FixedChoice[] choices, int maximumWidth, int start, int end)
        {
            var root = GetState(rule, start);
            var search = new BoundedSearch(start);
            // 各要素が入力を進めるため、入力長を超える回数の反復はありません。
            var maximum = (int)System.Numerics.BigInteger.Min(repetition.Maximum!.Value, _source.Length - start);
            while (_pending.Count > 0) {
                var state = _pending.Dequeue();
                state.IsQueued = false;
                if (!ReferenceEquals(state, root)) {
                    Evaluate(state);
                    continue;
                }

                if (!ScheduleBoundedChoices(root, choices, maximum, search, end))
                    continue;

                // 参照先を従来と同じ順序で予約してから、末尾に届く経路だけを照合します。
                foreach (var path in MatchBoundedOrDependentRepetition(
                    repetition, start, root, stable: true, maximumElementWidth: maximumWidth, requiredEnd: end)) {
                    if (path.End == end) {
                        return new AbnfByteMatch(_source, rule.Name, start, end - start,
                            path.Children is { } children ? new MatchChildren(children) : Array.Empty<AbnfByteMatch>());
                    }
                }
            }
            return null;
        }

        private bool ScheduleBoundedChoices(
            RuleState root, FixedChoice[] choices, int maximum, BoundedSearch search, int requiredEnd)
        {
            var steps = search.Steps;
            var firstChanged = search.FirstChanged;
            if (firstChanged < steps.Count) {
                // 幅優先の探索順を保つため、変化した位置より後に発見した経路だけ再構築します。
                var retained = firstChanged == 0 ? 1 : steps[firstChanged - 1].DiscoveredCount;
                for (var index = retained; index < steps.Count; index++)
                    search.Seen.Remove(steps[index].Offset);
                steps.RemoveRange(retained, steps.Count - retained);

                for (var index = firstChanged; index < steps.Count; index++) {
                    var step = steps[index];
                    if (step.Count < maximum)
                        ScheduleBoundedStep(root, choices, search, step, index);
                    steps[index] = step with { DiscoveredCount = steps.Count };
                }
                search.FirstChanged = steps.Count;
            }

            return search.Seen.Contains(requiredEnd);
        }

        private void ScheduleBoundedStep(
            RuleState root, FixedChoice[] choices, BoundedSearch search, BoundedSearchStep step, int index)
        {
            var offset = step.Offset;
            // 同じ位置への最短経路で、後続の参照先はすべて予約できます。
            foreach (var (terminal, referenced) in choices) {
                if (referenced is null) {
                    if (terminal.Width <= _source.Length - offset && MatchesFixedTerminal(terminal, offset))
                        search.Add(offset + terminal.Width, step.Count + 1);
                }
                else {
                    var target = GetState(referenced, offset);
                    ObserveMatches(target, root, search, () => search.MarkChanged(index, offset));
                    foreach (var end in target.MatchEnds)
                        search.Add(end, step.Count + 1);
                }
            }
        }

        private AbnfByteMatch? MatchSaturatedRepetition(Rule root, FixedTerminal terminal, Rule? referenced, int start, int end)
        {
            var width = terminal.Width;
            for (var offset = start; offset < end; offset += width) {
                if (!MatchesFixedTerminal(terminal, offset))
                    return null;
            }

            if (referenced is null)
                return new AbnfByteMatch(_source, root.Name, start, end - start, Array.Empty<AbnfByteMatch>());

            var children = new AbnfByteMatch[(end - start) / width];
            for (var index = 0; index < children.Length; index++) {
                children[index] = new AbnfByteMatch(_source, referenced.Name, start + index * width, width, Array.Empty<AbnfByteMatch>());
            }
            return new AbnfByteMatch(_source, root.Name, start, end - start, Array.AsReadOnly(children));
        }

        private readonly record struct SequenceField(
            int Index, Rule Rule, AbnfRepetition? Repetition, (FixedTerminal Prefix, FixedTerminal Ending)? Recursion,
            bool IsInline, bool IsOptional);

        private readonly record struct FixedTerminal(AbnfExpression Expression, int Width);

        private readonly record struct FixedChoice(FixedTerminal Terminal, Rule? Rule);

        private readonly record struct BoundedSearchStep(int Offset, int Count, int DiscoveredCount = 0);

        private sealed class BoundedSearch(int offset)
        {
            public List<BoundedSearchStep> Steps { get; } = [new BoundedSearchStep(offset, 0)];
            public HashSet<int> Seen { get; } = [offset];
            public int FirstChanged { get; set; }

            public void Add(int nextOffset, int count)
            {
                if (Seen.Add(nextOffset))
                    Steps.Add(new BoundedSearchStep(nextOffset, count));
            }

            public void MarkChanged(int index, int offset)
            {
                if (index < Steps.Count && Steps[index].Offset == offset)
                    FirstChanged = Math.Min(FirstChanged, index);
            }
        }
    }
}
