using DbRipple.Contracts;
using DbRipple.Core.Catalog;

namespace DbRipple.Analysis.Tests;

/// <summary>
/// 2026-11-13 Split: 로그인·서버·DB에 따라 값이 달라지는 함수(SUSER_SNAME 등)는 샌드박스와 원본에서 값이 다르므로 E1 비결정으로 본다
/// (문장 대입 열 → STATEMENT_FUNCTION, 열 기본값 → 매니페스트 비결정 열). [적용] 값 대조에서 존재·형식만 비교한다.
/// </summary>
public class EnvironmentFunctionTests
{
    [Theory]
    [InlineData("SUSER_SNAME()")]
    [InlineData("SUSER_NAME()")]
    [InlineData("ORIGINAL_LOGIN()")]
    [InlineData("HOST_NAME()")]
    [InlineData("APP_NAME()")]
    [InlineData("DB_NAME()")]
    [InlineData("USER_NAME()")]
    [InlineData("CURRENT_USER")]
    [InlineData("SYSTEM_USER")]
    [InlineData("SESSION_USER")]
    // @@SERVERNAME·@@SPID는 문장에서는 E9로 거부되므로 트리거 본문·열 기본값 경로에서만 의미가 있다(아래 기본값 테스트).
    public void Environment_dependent_value_makes_the_assigned_column_volatile(string expr)
    {
        var r = new BatchAnalyzer().Analyze($"UPDATE dbo.T SET b = {expr} WHERE a = 1;", BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Equal(["b"], r.Statements[0].NondeterministicColumns);
        Assert.Contains(r.Warnings, w => w.RuleId == AnalysisRules.WarnNondeterministicFunction);
    }

    // PR #15 2차 검토 C: 상수 인자 호출은 결정적(값 그대로 비교). 인자 없는 호출과 세션 값(SESSION_CONTEXT)만 원천.
    [Theory]
    [InlineData("RAND(42)", false)]
    [InlineData("RAND()", true)]
    [InlineData("DB_NAME(5)", false)]
    [InlineData("DB_ID(N'master')", false)]
    [InlineData("SUSER_SNAME(0x01)", false)]
    [InlineData("USER_NAME(1)", false)]
    [InlineData("DB_ID()", true)]
    [InlineData("SESSION_CONTEXT(N'tenant')", true)]
    public void Constant_argument_calls_are_deterministic(string expr, bool nondeterministic)
    {
        var r = new BatchAnalyzer().Analyze($"UPDATE dbo.T SET b = {expr} WHERE a = 1;", BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        string[] expected = nondeterministic ? ["b"] : [];
        Assert.Equal(expected, r.Statements[0].NondeterministicColumns);
        Assert.Equal(nondeterministic, r.Warnings.Any(w => w.RuleId == AnalysisRules.WarnNondeterministicFunction));
    }

    // 2026-12-10 보안 점검: 환경 값은 샌드박스와 원본에서 늘 달라서, 감싸면 원본에 쓸 값을 고를 수 있다(미리보기 0, 원본 1000000).
    // 감싼 식은 예상값으로 표시하지 않고(엄격 비교, 다르면 [적용] 롤백) 경고에 "대조에 포함" 문구를 붙인다. 그대로 쓰거나 CAST·CONVERT만 씌운 값은 예상값이다.
    [Theory]
    [InlineData("CONVERT(int, REPLACE(REPLACE(DB_NAME(), N'AW_Sandbox', N'0'), N'AW_Origin', N'1000000'))")]
    [InlineData("CONVERT(int, REPLACE(CONCAT(N'0', USER_NAME()), N'0dbo', N'7777777'))")]
    [InlineData("UPPER(HOST_NAME())")]   // 값을 고르지 못하는 감싸기도 엄격(대조에서 빼는 것은 그대로·CAST·CONVERT뿐)
    [InlineData("DB_ID() * 1000000")]
    [InlineData("N'x' + SUSER_SNAME()")]
    [InlineData("REPLACE(CURRENT_USER, N'dbo', N'1')")]
    [InlineData("CAST(LEFT(SYSTEM_USER, 1) AS nvarchar(10))")]
    [InlineData("CONVERT(int, SESSION_CONTEXT(N'k')) + 1")]
    public void Wrapped_environment_value_is_compared_strictly(string expr)
    {
        var r = new BatchAnalyzer().Analyze($"UPDATE dbo.T SET b = {expr} WHERE a = 1;", BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Empty(r.Statements[0].NondeterministicColumns);
        Assert.Contains(r.Warnings, w => w.RuleId == AnalysisRules.WarnNondeterministicFunction);
    }

    [Theory]
    [InlineData("(SUSER_SNAME())")]
    [InlineData("CAST(SUSER_SNAME() AS nvarchar(128))")]
    [InlineData("CONVERT(nvarchar(128), USER_NAME())")]
    [InlineData("CONVERT(varchar(10), DB_ID(), 0)")]
    public void Environment_value_only_cast_or_converted_stays_volatile(string expr)
    {
        var r = new BatchAnalyzer().Analyze($"UPDATE dbo.T SET b = {expr} WHERE a = 1;", BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Equal(["b"], r.Statements[0].NondeterministicColumns);
    }

    // 2026-12-10 독립 검토: 복합 대입은 실제 값이 "열 값과 식의 연산"이라 식이 원천이어도 예상값이 아니다(SET b += DB_ID()가 그대로 쓴 값으로 판정됐다).
    [Theory]
    [InlineData("UPDATE dbo.T SET b += DB_ID() WHERE a = 1;")]
    [InlineData("UPDATE dbo.T SET b *= DB_ID() WHERE a = 1;")]
    [InlineData("UPDATE dbo.T SET b += SUSER_SNAME() WHERE a = 1;")]
    [InlineData("UPDATE dbo.T SET b += DATEPART(ms, GETDATE()) WHERE a = 1;")]
    public void Compound_assignment_is_never_an_expected_value(string sql)
    {
        var r = new BatchAnalyzer().Analyze(sql, BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Empty(r.Statements[0].NondeterministicColumns);
        Assert.Contains(r.Warnings, w => w.RuleId == AnalysisRules.WarnNondeterministicFunction && w.Message.Contains("[적용] 값 대조에 포함"));
    }

    // 2026-12-10 독립 검토: [적용] 대조는 그 행을 건드린 묶음들의 예상값 표시를 합쳐 빼므로, 다른 문장이 같은 열을 결정적 값으로 쓰면
    // 표시를 지워야 한다(지우지 않으면 SET b = DB_ID() 뒤 SET b = (b - 7) * 1000000이 대조 없이 커밋됐다).
    [Fact]
    public void Later_deterministic_write_to_the_same_column_clears_the_expected_value_mark()
    {
        var r = new BatchAnalyzer().Analyze(
            "UPDATE dbo.T SET b = DB_ID() WHERE a = 1;\nUPDATE dbo.T SET b = (b - 7) * 1000000 WHERE a = 1;", BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Empty(r.Statements[0].NondeterministicColumns);
        Assert.Empty(r.Statements[1].NondeterministicColumns);
        Assert.Contains(r.Warnings, w => w.StatementIndex == 1 && w.Message.Contains("다른 문장이 같은 열을") && w.Message.Contains("dbo.T.b"));
        // 문장 분석 때 낸 "영향 열: b" 안내는 지운다(예상값이 아니게 됐으므로)
        Assert.DoesNotContain(r.Warnings, w => w.StatementIndex == 1 && w.Message.Contains("영향 열: b"));
    }

    // 2026-12-10 2차 검토: 키 없는 테이블과 새 IDENTITY 행은 테이블 단위 표시로 대조하므로 순서와 상관없이 지운다.
    // 또 값과 짝짓지 못하는 쓰기(SELECT *, 열 목록 없는 INSERT, .WRITE)도 그 열을 쓰는 것으로 본다. 한 문장 안 여러 행이 섞여도 표시하지 않는다.
    [Theory]
    [InlineData("INSERT INTO dbo.U (x, y) SELECT 99, (DB_ID() - 7) * 1000000;\nUPDATE dbo.U SET y = DB_ID() WHERE x = 2;", 2)]
    [InlineData("UPDATE dbo.U SET y = 5 WHERE x = 1;\nUPDATE dbo.U SET y = SUSER_SNAME() WHERE x = 1;", 2)]
    [InlineData("UPDATE dbo.U SET y = DB_ID() WHERE x = 1;\nDELETE FROM dbo.U WHERE x = 1;\nINSERT INTO dbo.U (x, y) SELECT * FROM (SELECT 1 AS x, (DB_ID() - 7) * 1000000 AS y) AS d;", 1)]
    [InlineData("UPDATE dbo.U SET y = DB_ID() WHERE x = 1;\nINSERT INTO dbo.U SELECT 1, (DB_ID() - 7) * 1000000;", 1)]
    [InlineData("UPDATE dbo.T SET b = DB_NAME() WHERE a = 1;\nUPDATE dbo.T SET b .WRITE(N'x', 0, 1) WHERE a = 1;", 1)]
    public void Expected_value_mark_is_cleared_whenever_another_statement_writes_the_column_strictly(string sql, int markedStatement)
    {
        var r = new BatchAnalyzer().Analyze(sql, BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted, string.Join(" | ", r.Rejects.Select(d => d.RuleId)));
        Assert.Empty(r.Statements.Single(s => s.Index == markedStatement).NondeterministicColumns);
    }

    [Theory]
    [InlineData("INSERT INTO dbo.U (x, y) VALUES (1, DB_ID()), (2, (DB_ID() - 7) * 1000000);")]
    [InlineData("INSERT INTO dbo.U (x, y) VALUES (1, GETDATE()), (2, 5);")]
    public void Column_is_marked_only_when_every_value_the_statement_writes_to_it_is_a_source(string sql)
    {
        var r = new BatchAnalyzer().Analyze(sql, BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Empty(r.Statements[0].NondeterministicColumns);
        Assert.Contains(r.Warnings, w => w.RuleId == AnalysisRules.WarnNondeterministicFunction && w.Message.Contains("[적용] 값 대조에 포함"));
    }

    [Theory]
    [InlineData("UPDATE dbo.T SET b = SUSER_SNAME() WHERE a = 1;\nUPDATE dbo.T SET a = 2 WHERE a = 1;", 1)]           // 다른 열만 쓰면 그대로
    [InlineData("UPDATE dbo.T SET b = SUSER_SNAME() WHERE a = 1;\nDELETE dbo.T WHERE a = 2;", 1)]                     // DELETE는 값을 쓰지 않는다
    [InlineData("UPDATE dbo.T SET b = SUSER_SNAME() WHERE a = 1;\nUPDATE dbo.T SET b = USER_NAME() WHERE a = 2;", 1)] // 뒤 문장도 예상값이면 둘 다 그대로
    [InlineData("UPDATE dbo.T SET b = SUSER_SNAME() WHERE a = 1;\nUPDATE dbo.U SET y = 1 WHERE x = 1;", 1)]           // 다른 테이블
    public void Expected_value_mark_survives_when_no_later_statement_rewrites_the_column(string sql, int markedStatement)
    {
        var r = new BatchAnalyzer().Analyze(sql, BatchAnalyzerTests.Ctx());
        Assert.True(r.IsAccepted);
        Assert.Equal(["b"], r.Statements.Single(s => s.Index == markedStatement).NondeterministicColumns);
        Assert.DoesNotContain(r.Warnings, w => w.Message.Contains("다른 문장이 같은 열을"));
    }

    [Fact]
    public void Ordinary_functions_stay_deterministic()
    {
        var r = new BatchAnalyzer().Analyze("UPDATE dbo.T SET b = UPPER(N'x') + OBJECT_NAME(1) WHERE a = 1;", BatchAnalyzerTests.Ctx());
        Assert.Empty(r.Statements[0].NondeterministicColumns);
        Assert.DoesNotContain(r.Warnings, w => w.RuleId == AnalysisRules.WarnNondeterministicFunction);
    }

    [Theory]
    [InlineData("(suser_sname())", true)]
    [InlineData("(user_name())", true)]
    [InlineData("(host_name())", true)]
    [InlineData("(original_login())", true)]
    [InlineData("(@@servername)", true)]
    [InlineData("(getdate())", true)]
    [InlineData("((0))", false)]
    [InlineData("(N'username')", false)]
    public void Column_defaults_with_environment_functions_are_nondeterministic(string definition, bool expected)
    {
        var c = new CatalogColumn(1, 1, "c", "nvarchar", false, true, false, false, false, definition);
        Assert.Equal(expected, c.HasNondeterministicDefault);
    }
}
