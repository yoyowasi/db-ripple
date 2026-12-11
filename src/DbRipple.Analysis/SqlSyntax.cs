using DbRipple.Contracts;
using DbRipple.Core.Catalog;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace DbRipple.Analysis;

/// <summary>ScriptDom 공통 도우미(파서, 이름, 별칭, 비결정 함수, 대입 열). SP4의 TriggerAnalyzer를 바탕으로 했다.</summary>
internal static class SqlSyntax
{
    /// <summary>
    /// 파서. D1 대상은 SQL Server 2025(호환성 170)이고 허용 목록이 DML 세 종류라 160과 170 사이에 GO·위치 동작 차이는 없다(SP4).
    /// 새 구문(JSON·VECTOR 인덱스 등)은 어차피 DDL이라 거부된다. 바꾸려면 이 한 줄만 고친다.
    /// </summary>
    public static TSqlParser NewParser() => new TSql170Parser(initialQuotedIdentifiers: true);

    public static TSqlFragment? Parse(string sql, out IList<ParseError> errors)
    {
        using var reader = new StringReader(sql);
        return NewParser().Parse(reader, out errors);
    }

    /// <summary>쓰여 있는 그대로의 이름("서버.DB.스키마.이름" 중 있는 부분).</summary>
    public static string Name(SchemaObjectName n)
    {
        var parts = new List<string>(4);
        if (n.ServerIdentifier != null) parts.Add(n.ServerIdentifier.Value);
        if (n.DatabaseIdentifier != null) parts.Add(n.DatabaseIdentifier.Value);
        if (n.SchemaIdentifier != null) parts.Add(n.SchemaIdentifier.Value);
        parts.Add(n.BaseIdentifier.Value);
        return string.Join('.', parts);
    }

    /// <summary>한 부분 이름 대상이 FROM 안의 별칭이면 그 실제 테이블 참조로 푼다(SP4). 아니면 그대로.</summary>
    public static NamedTableReference ResolveAlias(NamedTableReference target, FromClause? from)
    {
        var so = target.SchemaObject;
        if (from is null || so.SchemaIdentifier != null || so.DatabaseIdentifier != null) return target;
        var finder = new AliasFinder(so.BaseIdentifier.Value);
        from.Accept(finder);
        return finder.Found ?? target;
    }

    sealed class AliasFinder(string alias) : TSqlFragmentVisitor
    {
        public NamedTableReference? Found;
        public override void Visit(NamedTableReference n)
        {
            if (Found == null && string.Equals(n.Alias?.Value, alias, StringComparison.OrdinalIgnoreCase)) Found = n;
        }
    }

    // ---- 비결정 함수 ----

    /// <summary>
    /// 실행 환경(로그인·세션·서버·DB)에 따라 값이 달라지는 함수(2026-11-13 Split). 샌드박스(dbr_preview_user, 로컬 서버)와 원본(본인 로그인, 원본 서버)에서
    /// 값이 달라지므로 E1 비결정으로 보고 [적용] 값 대조에서 뺀다(존재·형식만 비교). 단 값을 그대로 쓴 대입만 빼고, REPLACE·산술 등으로 감싼 식은 원본 값을 마음대로
    /// 고를 수 있어 엄격 비교한다(2026-12-10, VariableFlow.DirectEnvironment). 아래 NondeterministicFunctions보다 먼저 선언해야 한다(정적 초기화 순서).
    /// </summary>
    public static readonly IReadOnlyList<string> EnvironmentFunctions =
    [
        "SUSER_SNAME", "SUSER_NAME", "SUSER_ID", "SUSER_SID", "ORIGINAL_LOGIN", "HOST_NAME", "HOST_ID", "APP_NAME",
        "DB_NAME", "DB_ID", "USER_NAME", "USER_ID", "SESSION_CONTEXT", "CONTEXT_INFO",
    ];

    static readonly HashSet<string> NondeterministicFunctions = new(
        ["GETDATE", "GETUTCDATE", "SYSDATETIME", "SYSUTCDATETIME", "SYSDATETIMEOFFSET", "NEWID", "NEWSEQUENTIALID", "RAND", "CRYPT_GEN_RANDOM", .. EnvironmentFunctions],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>인자 없는 호출(CURRENT_USER 등)과 전역 변수 중 환경 의존 값.</summary>
    public static readonly IReadOnlyList<string> EnvironmentValues =
        ["CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER", "@@SERVERNAME", "@@SERVICENAME", "@@SPID"];

    /// <summary>조각 안의 비결정 함수 호출(GETDATE 등, CURRENT_TIMESTAMP, NEXT VALUE FOR, 환경 의존 함수·값)을 찾는다.</summary>
    public static List<(string Name, TSqlFragment Node)> FindNondeterminism(TSqlFragment fragment)
    {
        var v = new NondeterminismFinder();
        fragment.Accept(v);
        return v.Hits;
    }

    /// <summary>
    /// 상수 인자면 결정적인 호출(2026-11-17, PR #15 2차 검토): RAND(시드)와 환경 함수의 상수 인자 호출(DB_ID('x'), DB_NAME(5), SUSER_SNAME(0x01) 등).
    /// SESSION_CONTEXT(N'키')는 세션 값이라 인자가 상수여도 비결정이다. 결정적으로 보면 [적용]은 값을 그대로 비교한다(다르면 롤백, 안전 쪽).
    /// </summary>
    static bool ConstantArgumentCall(FunctionCall n) =>
        n.Parameters.Count > 0 && n.Parameters.All(IsConstant)
        && !n.FunctionName.Value.Equals("SESSION_CONTEXT", StringComparison.OrdinalIgnoreCase)
        && (n.FunctionName.Value.Equals("RAND", StringComparison.OrdinalIgnoreCase) || EnvironmentFunctions.Contains(n.FunctionName.Value, StringComparer.OrdinalIgnoreCase));

    static bool IsConstant(ScalarExpression e) => e switch
    {
        ParenthesisExpression p => IsConstant(p.Expression),
        UnaryExpression { Expression: { } inner } => IsConstant(inner),
        NullLiteral => false,
        Literal => true,
        _ => false,
    };

    sealed class NondeterminismFinder : TSqlFragmentVisitor
    {
        public readonly List<(string, TSqlFragment)> Hits = [];
        public override void Visit(FunctionCall n)
        {
            if (NondeterministicFunctions.Contains(n.FunctionName.Value) && !ConstantArgumentCall(n)) Hits.Add((n.FunctionName.Value.ToUpperInvariant(), n));
        }
        public override void Visit(ParameterlessCall n)
        {
            switch (n.ParameterlessCallType)
            {
                case ParameterlessCallType.CurrentTimestamp: Hits.Add(("CURRENT_TIMESTAMP", n)); break;
                case ParameterlessCallType.CurrentUser: Hits.Add(("CURRENT_USER", n)); break;
                case ParameterlessCallType.SessionUser: Hits.Add(("SESSION_USER", n)); break;
                case ParameterlessCallType.SystemUser: Hits.Add(("SYSTEM_USER", n)); break;
                case ParameterlessCallType.User: Hits.Add(("USER", n)); break;
            }
        }
        public override void Visit(GlobalVariableExpression n)
        {
            if (EnvironmentValues.Contains(n.Name, StringComparer.OrdinalIgnoreCase)) Hits.Add((n.Name.ToUpperInvariant(), n));
        }
        public override void Visit(NextValueForExpression n) => Hits.Add(("NEXT VALUE FOR", n));
    }

    // ---- 대입 열(비결정 값으로 정해지는 열) ----

    /// <summary>
    /// INSERT/UPDATE/MERGE가 값을 대입하는 (열 이름, 값 식, 복합 대입) 쌍. 열 목록이 없는 INSERT는 tableColumns(대입 가능한 열 순서)를 쓴다.
    /// Compound는 <c>SET c += 식</c> 같은 복합 대입이다: 실제 값은 열 값과 식의 연산이라 식만 보고 원천으로 판정하면 안 된다(2026-12-10).
    /// </summary>
    public static IEnumerable<(string Column, ScalarExpression Value, bool Compound)> Assignments(TSqlFragment spec, Func<IReadOnlyList<string>?> tableColumns)
    {
        switch (spec)
        {
            case InsertSpecification ins:
                foreach (var a in InsertAssignments(ins.Columns, ins.InsertSource, tableColumns)) yield return a;
                break;
            case UpdateSpecification upd:
                foreach (var a in SetAssignments(upd.SetClauses)) yield return a;
                break;
            case MergeSpecification mrg:
                foreach (var clause in mrg.ActionClauses)
                {
                    switch (clause.Action)
                    {
                        case UpdateMergeAction u:
                            foreach (var a in SetAssignments(u.SetClauses)) yield return a;
                            break;
                        case InsertMergeAction i:
                            foreach (var a in InsertAssignments(i.Columns, i.Source, tableColumns)) yield return a;
                            break;
                    }
                }
                break;
        }
    }

    static IEnumerable<(string, ScalarExpression, bool)> SetAssignments(IList<SetClause> clauses)
    {
        foreach (var c in clauses)
            if (c is AssignmentSetClause { Column: { } col, NewValue: { } val } a)
                yield return (col.MultiPartIdentifier.Identifiers[^1].Value, val, a.AssignmentKind != AssignmentKind.Equals);
    }

    static IEnumerable<(string, ScalarExpression, bool)> InsertAssignments(IList<ColumnReferenceExpression> columns, InsertSource? source, Func<IReadOnlyList<string>?> tableColumns)
    {
        IReadOnlyList<string>? cols = columns.Count > 0
            ? columns.Select(c => c.MultiPartIdentifier.Identifiers[^1].Value).ToList()
            : tableColumns();
        if (cols is null) yield break;
        switch (source)
        {
            case ValuesInsertSource v:
                foreach (var row in v.RowValues)
                    for (var j = 0; j < row.ColumnValues.Count && j < cols.Count; j++)
                        yield return (cols[j], row.ColumnValues[j], false);
                break;
            case SelectInsertSource s:
                foreach (var q in QuerySpecifications(s.Select))
                    for (var j = 0; j < q.SelectElements.Count && j < cols.Count; j++)
                    {
                        if (q.SelectElements[j] is not SelectScalarExpression se) break; // * 뒤로는 위치를 알 수 없다
                        yield return (cols[j], se.Expression, false);
                    }
                break;
        }
    }

    public static IEnumerable<QuerySpecification> QuerySpecifications(QueryExpression? q)
    {
        switch (q)
        {
            case QuerySpecification qs: yield return qs; break;
            case BinaryQueryExpression b:
                foreach (var x in QuerySpecifications(b.FirstQueryExpression)) yield return x;
                foreach (var x in QuerySpecifications(b.SecondQueryExpression)) yield return x;
                break;
            case QueryParenthesisExpression p:
                foreach (var x in QuerySpecifications(p.QueryExpression)) yield return x;
                break;
        }
    }

    /// <summary>
    /// 값이 순수한 비결정 원천 식인 대입의 열 이름(중복 없음, 등장 순서, VariableFlow.IsSource). variables가 있으면 그 본문에서 비결정 값만 받는 변수도 원천이다
    /// (2026-11-17, <c>SET @t = GETDATE(); UPDATE … SET c = @t</c>). 하위 쿼리 필터·CASE 등 안에만 비결정 함수가 있는 값은 넣지 않는다(PR #15 검토, 엄격 비교).
    /// 한 문장이 같은 열에 여러 값을 쓰면(여러 행 VALUES, MERGE의 UPDATE·INSERT) 모두 원천일 때만 넣는다: 표시는 문장 단위라 원천 하나만 보고 넣으면
    /// <c>VALUES (1, DB_ID()), (2, (DB_ID() - 7) * 1000000)</c>의 둘째 행까지 대조에서 빠진다(2026-12-10).
    /// </summary>
    public static List<string> NondeterministicColumns(TSqlFragment spec, Func<IReadOnlyList<string>?> tableColumns, VariableFlow? variables = null)
    {
        var flow = variables ?? VariableFlow.Empty;
        var result = new List<string>();
        foreach (var g in Assignments(spec, tableColumns).GroupBy(a => a.Column, StringComparer.OrdinalIgnoreCase))
            if (g.All(a => !a.Compound && flow.IsSource(a.Value)))
                result.Add(g.Key);
        return result;
    }

    /// <summary>
    /// 값을 대입하는 열 가운데 예상값(NondeterministicColumns)이 아닌 열(중복 없음). 이 열은 [적용]에서 값으로 대조해야 하므로,
    /// 앞 문장이 같은 열을 예상값으로 표시했으면 그 표시를 지운다(2026-12-10: <c>SET b = DB_ID()</c> 뒤 <c>SET b = (b - 7) * 1000000</c>은
    /// 행 단위 표시 합집합 때문에 b 전체가 대조에서 빠졌다).
    /// </summary>
    public static List<string> StrictlyAssignedColumns(TSqlFragment spec, Func<IReadOnlyList<string>?> tableColumns, IReadOnlyCollection<string> nondeterministicColumns)
    {
        var result = new List<string>();
        foreach (var column in WrittenColumns(spec, tableColumns))
            if (!nondeterministicColumns.Contains(column, StringComparer.OrdinalIgnoreCase) && !result.Contains(column, StringComparer.OrdinalIgnoreCase))
                result.Add(column);
        return result;
    }

    /// <summary>
    /// 문장이 값을 쓰는 열 전부. 값과 짝짓지 못하는 쓰기(<c>INSERT … SELECT *</c>, 열 목록 없는 INSERT, <c>.WRITE</c>)도 넣는다:
    /// INSERT는 적은 열 목록(없으면 값을 받는 열 전체), UPDATE는 SET의 모든 열(복합 대입·<c>.WRITE</c> 포함)(2026-12-10 2차 검토).
    /// </summary>
    static IEnumerable<string> WrittenColumns(TSqlFragment spec, Func<IReadOnlyList<string>?> tableColumns)
    {
        IEnumerable<string> InsertColumns(IList<ColumnReferenceExpression> columns) =>
            columns.Count > 0 ? columns.Select(c => c.MultiPartIdentifier.Identifiers[^1].Value) : tableColumns() ?? [];
        IEnumerable<string> SetColumns(IList<SetClause> clauses)
        {
            foreach (var c in clauses)
                switch (c)
                {
                    case AssignmentSetClause { Column: { } col }:
                        yield return col.MultiPartIdentifier.Identifiers[^1].Value;
                        break;
                    case FunctionCallSetClause { MutatorFunction.CallTarget: MultiPartIdentifierCallTarget t }:
                        yield return t.MultiPartIdentifier.Identifiers[^1].Value;
                        break;
                }
        }
        switch (spec)
        {
            case InsertSpecification ins:
                foreach (var c in InsertColumns(ins.Columns)) yield return c;
                break;
            case UpdateSpecification upd:
                foreach (var c in SetColumns(upd.SetClauses)) yield return c;
                break;
            case MergeSpecification mrg:
                foreach (var clause in mrg.ActionClauses)
                    switch (clause.Action)
                    {
                        case UpdateMergeAction u:
                            foreach (var c in SetColumns(u.SetClauses)) yield return c;
                            break;
                        case InsertMergeAction i:
                            foreach (var c in InsertColumns(i.Columns)) yield return c;
                            break;
                    }
                break;
        }
    }

    /// <summary>
    /// 비결정 사용(hits) 가운데 예상값으로 표시하는 대입 값(순수 원천 식, NondeterministicColumns) 밖에 있는 것이 있는가.
    /// WHERE·하위 쿼리·CASE 안 등에 있으면 그 값은 [적용] 값 대조에 그대로 들어간다(2026-11-17, PR #15 2차 검토 경고 문구).
    /// </summary>
    public static bool HasUnmarkedNondeterminism(TSqlFragment spec, Func<IReadOnlyList<string>?> tableColumns, IEnumerable<(string Name, TSqlFragment Node)> hits)
    {
        var columns = NondeterministicColumns(spec, tableColumns);
        var marked = Assignments(spec, tableColumns).Where(a => columns.Contains(a.Column, StringComparer.OrdinalIgnoreCase)).Select(a => a.Value).ToList();
        return hits.Any(h => !marked.Any(v => h.Node.StartOffset >= v.StartOffset && h.Node.StartOffset + h.Node.FragmentLength <= v.StartOffset + v.FragmentLength));
    }

    /// <summary>열 목록이 없는 INSERT가 값을 받는 열 순서(계산·rowversion·IDENTITY 열은 값을 받지 않는다).</summary>
    public static IReadOnlyList<string>? InsertableColumns(DbCatalog catalog, CatalogTable? table) =>
        table is null ? null
            : catalog.Columns.Where(c => c.ObjectId == table.ObjectId && !c.IsComputed && !c.IsRowVersion && !c.IsIdentity)
                .OrderBy(c => c.ColumnId).Select(c => c.Name).ToList();
}

/// <summary>카탈로그 테이블 이름 해석(대소문자 무시, 정규 철자 반환).</summary>
internal sealed class TableResolver
{
    readonly Dictionary<string, CatalogTable> byName = new(StringComparer.OrdinalIgnoreCase);

    public TableResolver(DbCatalog catalog)
    {
        foreach (var t in catalog.Tables) byName.TryAdd(t.Schema + "." + t.Name, t);
    }

    public CatalogTable? Find(string schema, string name) => byName.GetValueOrDefault(schema + "." + name);

    public static string Display(CatalogTable t) => t.Schema + "." + t.Name;

    /// <summary>
    /// 이름을 "스키마.이름"으로 푼다. 3·4부분 이름은 쓴 그대로. 스키마를 생략했으면 preferredSchemas 순서로 카탈로그에서 찾고(Q4: 실행 사용자 기본 스키마 dbo),
    /// 없으면 마지막 후보 스키마를 붙인다.
    /// </summary>
    public (string Display, CatalogTable? Table) Resolve(SchemaObjectName n, params string[] preferredSchemas)
    {
        if (n.ServerIdentifier != null || n.DatabaseIdentifier != null) return (SqlSyntax.Name(n), null);
        var name = n.BaseIdentifier.Value;
        if (n.SchemaIdentifier != null)
        {
            var t = Find(n.SchemaIdentifier.Value, name);
            return (t is null ? n.SchemaIdentifier.Value + "." + name : Display(t), t);
        }
        foreach (var s in preferredSchemas)
        {
            var t = Find(s, name);
            if (t is not null) return (Display(t), t);
        }
        return (preferredSchemas[^1] + "." + name, null);
    }
}

/// <summary>스크립트 오프셋 ↔ (줄, 열). 줄바꿈은 \r\n, \n, \r. 열은 1부터 UTF-16 문자 수, 끝 위치는 마지막 문자를 포함한다.</summary>
internal sealed class LineIndex
{
    readonly List<int> starts = [0];
    readonly string text;

    public LineIndex(string text)
    {
        this.text = text;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') starts.Add(i + 1);
            else if (text[i] == '\r' && !(i + 1 < text.Length && text[i + 1] == '\n')) starts.Add(i + 1);
        }
    }

    public (int Line, int Column) At(int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var i = starts.BinarySearch(offset);
        if (i < 0) i = ~i - 1;
        return (i + 1, offset - starts[i] + 1);
    }

    /// <summary>[offset, offset+length) 구간의 위치(길이 0이면 1자로 본다).</summary>
    public SourceSpan Span(int offset, int length)
    {
        var (sl, sc) = At(offset);
        var (el, ec) = At(offset + Math.Max(1, length) - 1);
        return new SourceSpan { StartLine = sl, StartColumn = sc, EndLine = el, EndColumn = ec };
    }

    public SourceSpan Span(TSqlFragment f) => Span(f.StartOffset, f.FragmentLength);

    /// <summary>오프셋이 있는 줄의 글자(줄바꿈 제외).</summary>
    public string LineText(int offset)
    {
        var (line, _) = At(offset);
        var start = starts[line - 1];
        var end = line < starts.Count ? starts[line] : text.Length;
        return text[start..end].TrimEnd('\r', '\n');
    }

    /// <summary>오프셋에서 시작하는 공백 아닌 글자 덩어리(줄 끝까지)의 위치. 오류 표시용.</summary>
    public SourceSpan TokenSpanAt(int offset)
    {
        if (text.Length == 0) return Span(0, 1);
        offset = Math.Clamp(offset, 0, text.Length - 1);
        var end = offset;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return Span(offset, Math.Max(1, end - offset));
    }
}
