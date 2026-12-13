namespace Abnf;

public sealed partial class AbnfByteParser
{
    private sealed partial class MatchSession
    {
        /// <summary>再帰や反復を含む選択肢では、新しい候補を差分で照合します。</summary>
        private IEnumerable<Path> MatchRuleAlternative(AbnfExpression expression, RuleState state)
        {
            if (expression is AbnfAlternation alternation)
                return alternation.Alternatives.SelectMany(part => MatchRuleAlternative(part, state));

            if (expression is AbnfConcatenation { Elements.Count: 2 } concatenation
                && concatenation.Elements[0] is AbnfReference reference
                && _rules.TryGetValue(reference.Name, out var referencedRule)
                && ReferenceEquals(referencedRule, state.Rule)) {
                var suffix = concatenation.Elements[1];
                if (suffix is AbnfReference suffixReference
                    && _rules.TryGetValue(suffixReference.Name, out var suffixRule)
                    && !ReferenceEquals(suffixRule, state.Rule)) {
                    return MatchLeftRecursiveReference(state, suffixRule);
                }

                if (IsTerminalExpression(suffix)) {
                    state.Dependents.Add(state);
                    var cursors = state.LeftRecursionCursors ??= [];
                    cursors.TryGetValue(concatenation, out var start);
                    var end = state.MatchEnds.Count;
                    cursors[concatenation] = end;
                    return ExtendLeftRecursiveMatches(suffix, state, start, end);
                }
            }

            if (expression is AbnfConcatenation { Elements.Count: 2 } rightRecursive
                && UnwrapGroup(rightRecursive.Elements[0]) is (AbnfLiteral or AbnfNumeric)
                && UnwrapGroup(rightRecursive.Elements[1]) is AbnfReference self
                && _rules.TryGetValue(self.Name, out var selfRule)
                && ReferenceEquals(selfRule, state.Rule)) {
                return MatchRightRecursiveReference(rightRecursive, state);
            }

            if (UnwrapGroup(expression) is AbnfReference alias
                && _rules.TryGetValue(alias.Name, out var aliasRule) && !ReferenceEquals(aliasRule, state.Rule)) {
                return MatchNewReferencePaths(expression, aliasRule, state);
            }

            if (UnwrapGroup(expression) is AbnfConcatenation leading
                && leading.Elements.Count >= 2
                && UnwrapGroup(leading.Elements[0]) is AbnfReference leadingReference
                && _rules.TryGetValue(leadingReference.Name, out var leadingRule)
                && !ReferenceEquals(leadingRule, state.Rule)
                && leading.Elements.Skip(1).All(IsTerminalExpression)) {
                var paths = MatchNewReferencePaths(expression, leadingRule, state);
                return MatchConcatenation(leading.Elements, paths, state, firstElement: 1);
            }

            if (UnwrapGroup(expression) is AbnfRepetition repetition
                && GetIncrementalRepetition(repetition, state) is { } repeatedRule) {
                return MatchUnboundedReferenceRepetition(repeatedRule, state.Offset, state, expression);
            }

            if (UnwrapGroup(expression) is AbnfConcatenation sequence
                && sequence.Elements.Count > 0
                && UnwrapGroup(sequence.Elements[0]) is AbnfRepetition first
                && GetIncrementalRepetition(first, state) is { } firstRule) {
                // 先頭の反復だけで、同じ無制限反復を続けた場合の到達位置をすべて探索できます。
                var firstSuffix = 1;
                while (first.Minimum.IsZero && firstSuffix < sequence.Elements.Count
                    && Equals(first, UnwrapGroup(sequence.Elements[firstSuffix])))
                    firstSuffix++;

                if (firstSuffix < sequence.Elements.Count
                    && UnwrapGroup(sequence.Elements[firstSuffix]) is AbnfReference following
                    && _rules.TryGetValue(following.Name, out var followingRule)
                    && sequence.Elements.Skip(firstSuffix + 1).All(IsTerminalExpression)) {
                    var paths = MatchRepetitionWithSuffix(sequence, firstRule, followingRule, state);
                    return sequence.Elements.Count == firstSuffix + 1
                        ? paths
                        : MatchConcatenation(sequence.Elements, paths, state, firstElement: firstSuffix + 1);
                }

                // 後続が終端式だけなら、既に調べた反復経路を渡し直す必要がありません。
                if (sequence.Elements.Skip(firstSuffix).All(IsTerminalExpression)) {
                    var paths = MatchUnboundedReferenceRepetition(firstRule, state.Offset, state, expression);
                    return firstSuffix == sequence.Elements.Count
                        ? paths
                        : MatchConcatenation(sequence.Elements, paths, state, firstElement: firstSuffix);
                }

                if (sequence.Elements.Skip(firstSuffix).All(part =>
                    UnwrapGroup(part) is AbnfReference reference && _rules.ContainsKey(reference.Name)
                    || IsTerminalExpression(part) || GetFixedRepeatedRule(part, state) is not null)) {
                    return MatchRepetitionWithSuffixChain(sequence, firstRule, state, firstSuffix);
                }
            }

            return Match(expression, state.Offset, state);
        }

        /// <summary>参照先の規則に追加された終了候補だけを読み取ります。</summary>
        private IEnumerable<Path> MatchNewReferencePaths(AbnfExpression expression, Rule rule, RuleState state)
        {
            var cursors = state.ReferenceCursors ??= [];
            var target = GetState(rule, state.Offset);
            target.Dependents.Add(state);
            cursors.TryGetValue(expression, out var start);
            var end = target.MatchEnds.Count;
            cursors[expression] = end;
            return ReadMatches(target, end, start);
        }

        /// <summary>先頭の反復と後続の各要素の候補を保持し、変更が伝わった位置から連結を評価します。</summary>
        private IEnumerable<Path> MatchRepetitionWithSuffixChain(
            AbnfConcatenation sequence, RepeatedExpression repeated, RuleState caller, int firstSuffix)
        {
            var repetition = GetReferencedRepetition(repeated, caller.Offset, caller, sequence);
            var steps = repetition.Steps;
            var firstChanged = repetition.FirstChanged;
            AdvanceReferencedRepetition(repeated, caller, repetition);

            var stages = repetition.SuffixChain ??= Enumerable.Range(firstSuffix, sequence.Elements.Count - firstSuffix)
                .Select(index => new ConcatenationStage(UnwrapGroup(sequence.Elements[index]))).ToArray();
            var skip = repeated.FirstResultIndex;
            var inputCount = Math.Max(0, steps.Count - skip);
            firstChanged = Math.Max(0, firstChanged - skip);
            Func<int, Path> readPath = index => steps[index + skip].Path;
            foreach (var stage in stages) {
                firstChanged = GetFixedRepeatedRule(stage.Element, caller) is { } repeatedRule
                    ? AdvanceFixedRepetitionStage(stage, repeatedRule, caller, inputCount, firstChanged, readPath)
                    : AdvanceConcatenationStage(stage, caller, inputCount, firstChanged, readPath);
                // この要素の候補列と、その変化が始まる位置を次の要素に引き継ぎます。
                inputCount = stage.Paths.Count;
                readPath = index => stage.Paths[index];
            }

            return stages[stages.Length - 1].Paths.Skip(firstChanged);
        }

        /// <summary>各要素の候補順を保持し、入力か参照先が変わった位置から連結をやり直します。</summary>
        private int AdvanceConcatenationStage(
            ConcatenationStage stage, RuleState caller, int inputCount, int firstChanged, Func<int, Path> readPath)
        {
            var start = Math.Min(firstChanged, stage.FirstChanged);
            // OutputCounts には、各入力候補まで処理した時点の累計出力数が入ります。
            var retainedCount = start == 0 ? 0 : stage.OutputCounts[start - 1];
            for (var index = retainedCount; index < stage.Paths.Count; index++)
                stage.Seen.Remove(stage.Paths[index].End);
            stage.Paths.RemoveRange(retainedCount, stage.Paths.Count - retainedCount);
            stage.OutputCounts.RemoveRange(start, stage.OutputCounts.Count - start);

            for (var index = start; index < inputCount; index++) {
                var path = readPath(index);
                var candidates = MatchConcatenationElement(stage, caller, path.End, index);
                foreach (var next in candidates) {
                    if (stage.Seen.Add(next.End))
                        stage.Paths.Add(new Path(next.End, ChildSequence.Concat(path.Children, next.Children)));
                }
                stage.OutputCounts.Add(stage.Paths.Count);
            }

            stage.FirstChanged = inputCount;
            return retainedCount;
        }

        /// <summary>入力を必ず進める固定幅の規則を、回数制限なしで繰り返す式か調べます。</summary>
        private Rule? GetFixedRepeatedRule(AbnfExpression expression, RuleState caller) =>
            UnwrapGroup(expression) is AbnfRepetition { Minimum.IsZero: true, Maximum: null } repetition
            && GetFixedChoice(repetition.Element) is { Terminal.Width: > 0, Rule: { } rule }
            && !ReferenceEquals(rule, caller.Rule) ? rule : null;

        /// <summary>固定幅の反復を含む連結の一段を更新し、影響を受けない出力候補を再利用します。</summary>
        /// <returns>更新前と共通する出力候補の先頭部分の件数です。</returns>
        private int AdvanceFixedRepetitionStage(
            ConcatenationStage stage, Rule rule, RuleState caller, int inputCount, int firstChanged, Func<int, Path> readPath)
        {
            var start = Math.Min(firstChanged, stage.FirstChanged);
            var owners = stage.RepetitionOwners ??= [];
            // 入力の経路に変化がなければ、規則の一致が増えた位置までの経路を残せます。
            var resume = stage.FirstChanged < firstChanged && stage.ChangedOutput < stage.Paths.Count;
            var retainedCount = resume ? stage.ChangedOutput + 1 : start == 0 ? 0 : stage.OutputCounts[start - 1];
            for (var index = retainedCount; index < stage.Paths.Count; index++)
                stage.Seen.Remove(stage.Paths[index].End);
            stage.Paths.RemoveRange(retainedCount, stage.Paths.Count - retainedCount);
            owners.RemoveRange(retainedCount, owners.Count - retainedCount);
            stage.OutputCounts.RemoveRange(start, stage.OutputCounts.Count - start);

            if (resume) {
                ExpandFixedRepetitionStage(stage, rule, caller, start, retainedCount - 1);
                stage.OutputCounts.Add(stage.Paths.Count);
                start++;
            }

            for (var index = start; index < inputCount; index++) {
                var path = readPath(index);
                if (stage.Seen.Add(path.End)) {
                    var outputIndex = stage.Paths.Count;
                    stage.Paths.Add(path);
                    owners.Add(index);
                    ExpandFixedRepetitionStage(stage, rule, caller, index, outputIndex);
                }
                stage.OutputCounts.Add(stage.Paths.Count);
            }

            stage.FirstChanged = inputCount;
            stage.ChangedOutput = int.MaxValue;
            return retainedCount;
        }

        /// <summary>現在の候補を固定幅の規則で延長し、未確定の参照先か到達済みの位置で止めます。</summary>
        private void ExpandFixedRepetitionStage(
            ConcatenationStage stage, Rule rule, RuleState caller, int inputIndex, int outputIndex)
        {
            while (true) {
                var path = stage.Paths[outputIndex];
                var target = GetState(rule, path.End);
                var index = outputIndex;
                ObserveMatches(target, caller, stage, () => stage.MarkRepetitionChanged(inputIndex, index, target.Offset));
                if (target.MatchEnds.Count == 0)
                    return;

                var end = target.MatchEnds[0];
                if (!stage.Seen.Add(end))
                    return;

                outputIndex = stage.Paths.Count;
                stage.Paths.Add(new Path(end, ChildSequence.Concat(path.Children, new ChildSequence(target.Matches[end]))));
                stage.RepetitionOwners!.Add(inputIndex);
            }
        }

        /// <summary>連結の一要素を照合し、規則参照の場合は候補が増えたときの再評価を登録します。</summary>
        private IEnumerable<Path> MatchConcatenationElement(
            ConcatenationStage stage, RuleState caller, int offset, int index)
        {
            if (stage.Element is not AbnfReference reference)
                return Match(stage.Element, offset, caller);

            var target = GetState(_rules[reference.Name], offset);
            ObserveMatches(target, caller, stage, () => stage.FirstChanged = Math.Min(stage.FirstChanged, index));
            return ReadMatches(target, target.MatchEnds.Count);
        }

        /// <summary>入力を進める右再帰では、参照先に追加された候補だけを読み取ります。</summary>
        private IEnumerable<Path> MatchRightRecursiveReference(
            AbnfConcatenation sequence, RuleState state)
        {
            var cursors = state.RightRecursionCursors ??= [];
            if (!cursors.TryGetValue(sequence, out var cursor)) {
                var element = UnwrapGroup(sequence.Elements[0]);
                var prefix = element is AbnfLiteral literal
                    ? MatchLiteral(literal, state.Offset)
                    : MatchNumeric((AbnfNumeric)element, state.Offset);
                if (prefix.Length == 0)
                    return [];
                if (prefix[0].End == state.Offset)
                    return MatchConcatenation(sequence.Elements, prefix, state, firstElement: 1);

                var target = GetState(state.Rule, prefix[0].End);
                target.Dependents.Add(state);
                cursor = (target, 0);
            }

            var (reference, start) = cursor;
            var end = reference.MatchEnds.Count;
            cursors[sequence] = (reference, end);
            return ReadMatches(reference, end, start);
        }

        /// <summary>反復で新たに到達した位置と、後続規則で新たに得られた一致を処理します。</summary>
        private IEnumerable<Path> MatchRepetitionWithSuffix(
            AbnfConcatenation sequence, RepeatedExpression repeatedRule, Rule suffixRule, RuleState caller)
        {
            var repetition = GetReferencedRepetition(repeatedRule, caller.Offset, caller, sequence);
            var index = repetition.FirstChanged;
            var steps = repetition.Steps;
            // 通常の連結と同じ順序で、反復を展開してから後続規則の評価を予約します。
            AdvanceReferencedRepetition(repeatedRule, caller, repetition);

            var suffixes = repetition.Suffixes ??= new RepetitionSuffixes();
            for (index = Math.Max(index, repeatedRule.FirstResultIndex); index < steps.Count; index++) {
                var offset = steps[index].Path.End;
                if (!suffixes.ByOffset.TryGetValue(offset, out var suffix)) {
                    var target = GetState(suffixRule, offset);
                    suffix = new RepetitionSuffix(target);
                    suffixes.ByOffset.Add(offset, suffix);
                    ObserveMatches(target, caller, suffixes, () => suffixes.Changed.Add(suffix));
                }

                suffix.PrefixIndex = index;
                if (suffix.MatchCount < suffix.Target.MatchEnds.Count)
                    suffixes.Changed.Add(suffix);
            }

            if (suffixes.Changed.Count == 0)
                return [];

            List<Path> paths = [];
            // 複数の経路が同じ終了位置に届く場合に備え、反復の探索順で結合します。
            foreach (var suffix in suffixes.Changed.OrderBy(suffix => suffix.PrefixIndex)) {
                var target = suffix.Target;
                var prefixIndex = suffix.PrefixIndex;
                if (prefixIndex >= steps.Count || steps[prefixIndex].Path.End != target.Offset)
                    continue;

                var prefix = steps[prefixIndex].Path;
                var count = target.MatchEnds.Count;
                for (var matchIndex = suffix.MatchCount; matchIndex < count; matchIndex++) {
                    var end = target.MatchEnds[matchIndex];
                    paths.Add(new Path(end, ChildSequence.Concat(prefix.Children, new ChildSequence(target.Matches[end]))));
                }
                suffix.MatchCount = count;
            }
            suffixes.Changed.Clear();
            return paths;
        }

        /// <summary>先頭候補ごとに、後続規則に追加された一致だけを結合します。</summary>
        private IEnumerable<Path> MatchLeftRecursiveReference(RuleState state, Rule suffixRule)
        {
            state.Dependents.Add(state);
            var suffixes = state.LeftRecursiveSuffixes ??= [];
            if (!suffixes.TryGetValue(suffixRule, out var suffixesForRule)) {
                suffixesForRule = new LeftRecursiveSuffixes();
                suffixes.Add(suffixRule, suffixesForRule);
            }

            var prefixes = suffixesForRule.Prefixes;
            var changed = suffixesForRule.Changed;
            for (var index = prefixes.Count; index < state.MatchEnds.Count; index++) {
                var suffix = GetState(suffixRule, state.MatchEnds[index]);
                var prefixIndex = index;
                ObserveMatches(suffix, state, suffixesForRule, () => changed.Add(prefixIndex));
                prefixes.Add((suffix, 0));
                if (suffix.MatchEnds.Count > 0)
                    changed.Add(index);
            }

            List<Path> paths = [];
            // 再評価でも、先頭候補が見つかった順に結合します。
            foreach (var index in changed) {
                var prefixEnd = state.MatchEnds[index];
                var (target, matchedCount) = prefixes[index];
                var count = target.MatchEnds.Count;
                var prefix = new ChildSequence(state.Matches[prefixEnd]);
                for (var matchIndex = matchedCount; matchIndex < count; matchIndex++) {
                    var end = target.MatchEnds[matchIndex];
                    paths.Add(new Path(end, ChildSequence.Concat(prefix, new ChildSequence(target.Matches[end]))));
                }

                prefixes[index] = (target, count);
            }

            changed.Clear();
            // 連結の照合と同じように、後続規則の評価を予約してから候補を返します。
            return paths;
        }

        /// <summary>指定した候補だけを対象に、自己参照の後続式を照合します。</summary>
        private IEnumerable<Path> ExtendLeftRecursiveMatches(
            AbnfExpression suffix, RuleState state, int start, int end)
        {
            // 評価中に得られた候補は、次回の評価で延長します。
            for (var index = start; index < end; index++) {
                var prefixEnd = state.MatchEnds[index];
                foreach (var next in Match(suffix, prefixEnd, state))
                    yield return new Path(next.End, new ChildSequence(state.Matches[prefixEnd]));
            }
        }

        /// <summary>各要素の一致終了位置を次の要素の開始位置として、連結全体を照合します。</summary>
        private IEnumerable<Path> MatchConcatenation(
            IReadOnlyList<AbnfExpression> elements, int offset, RuleState caller, Action<RuleState>? observeReference = null) =>
            MatchConcatenation(elements, [new Path(offset, null)], caller, observeReference: observeReference);

        /// <summary>渡された候補から連結の残りを照合し、終了位置ごとに最初の経路を保持します。</summary>
        private IEnumerable<Path> MatchConcatenation(
            IReadOnlyList<AbnfExpression> elements, IEnumerable<Path> initialPaths, RuleState caller,
            int firstElement = 0, Action<RuleState>? observeReference = null)
        {
            List<Path> paths = initialPaths as List<Path> ?? initialPaths.ToList();
            List<Path> nextPaths = [];
            var seenEnds = new HashSet<int>();
            // 同じ位置で終わる経路は次の要素を同じ位置から照合するため、最初の経路を残す。
            for (var index = firstElement; index < elements.Count && paths.Count > 0; index++) {
                nextPaths.Clear();
                seenEnds.Clear();
                if (UnwrapGroup(elements[index]) is AbnfRepetition { Minimum.IsZero: true, Maximum: null } repetition
                    && (IsTerminalExpression(repetition.Element)
                        || (paths.Count > 1 && HasStableMatchesDuringEvaluation(repetition.Element, caller.Rule)))) {
                    MatchRepetitionFromPaths(repetition.Element, paths, nextPaths, seenEnds, caller, observeReference);
                }
                else {
                    foreach (var path in paths) {
                        foreach (var next in Match(elements[index], path.End, caller, observeReference)) {
                            if (seenEnds.Add(next.End))
                                nextPaths.Add(new Path(next.End, ChildSequence.Concat(path.Children, next.Children)));
                        }
                    }
                }

                (paths, nextPaths) = (nextPaths, paths);
            }

            return paths;
        }

        /// <summary>先行経路の探索結果を共有しながら、各開始候補から無制限の反復を展開します。</summary>
        private void MatchRepetitionFromPaths(AbnfExpression element, List<Path> paths,
            List<Path> results, HashSet<int> seen, RuleState caller, Action<RuleState>? observeReference)
        {
            foreach (var path in paths) {
                if (!seen.Add(path.End))
                    continue;

                // 先行経路が到達した位置から先は、その経路ですでに探索済みです。
                var index = results.Count;
                results.Add(path);
                for (; index < results.Count; index++) {
                    var current = results[index];
                    foreach (var next in Match(element, current.End, caller, observeReference)) {
                        if (seen.Add(next.End))
                            results.Add(new Path(next.End, ChildSequence.Concat(current.Children, next.Children)));
                    }
                }
            }
        }

        private sealed class LeftRecursiveSuffixes
        {
            public List<(RuleState Target, int MatchCount)> Prefixes { get; } = [];
            public SortedSet<int> Changed { get; } = [];
        }

        private sealed class ConcatenationStage(AbnfExpression element)
        {
            public AbnfExpression Element { get; } = element;
            public List<Path> Paths { get; } = [];
            public HashSet<int> Seen { get; } = [];
            public List<int> OutputCounts { get; } = [];
            public int FirstChanged { get; set; }
            public List<int>? RepetitionOwners { get; set; }
            public int ChangedOutput { get; set; } = int.MaxValue;

            /// <summary>現在の経路に対応する通知から、再評価が必要な最初の入力位置と出力位置を記録します。</summary>
            public void MarkRepetitionChanged(int inputIndex, int outputIndex, int offset)
            {
                if (outputIndex >= Paths.Count || Paths[outputIndex].End != offset
                    || RepetitionOwners![outputIndex] != inputIndex)
                    return;

                FirstChanged = Math.Min(FirstChanged, inputIndex);
                ChangedOutput = Math.Min(ChangedOutput, outputIndex);
            }
        }

        private sealed class RepetitionSuffixes
        {
            public Dictionary<int, RepetitionSuffix> ByOffset { get; } = [];
            public HashSet<RepetitionSuffix> Changed { get; } = [];
        }

        private sealed class RepetitionSuffix(RuleState target)
        {
            public RuleState Target { get; } = target;
            public int PrefixIndex { get; set; }
            public int MatchCount { get; set; }
        }
    }
}
