#if APPLY_INTEGRATION
// 실제 구현(Analysis·Execution·Diff·Attribution·Preview)이 필요한 DB 테스트. 병렬 구현 라운드에는 남의 프로젝트를 컴파일하지 않으려고
// 기본 빌드에서 빼 둔다. 테스트 라운드 실행: dotnet test tests\DbRipple.Apply.Tests -p:ApplyIntegration=true
// 기준선은 자기 dbrt_apl_ DB에서만 만든다(위험 5: [적용]은 원본에 COMMIT한다. 공유 AW_Origin·CascadeLab에는 쓰지 않는다).
using DbRipple.Analysis;
using DbRipple.Attribution;
using DbRipple.Contracts;
using DbRipple.Core.Baseline;
using DbRipple.Diff;
using DbRipple.Execution;
using DbRipple.Preview;
using DbRipple.TestSupport;

namespace DbRipple.Apply.Tests;

/// <summary>dbrt_apl_ 기준선 한 벌 + 실제 미리보기 파이프라인 + 적용 서비스.</summary>
sealed class ApplyLab : IAsyncDisposable
{
    readonly TestDatabases cleanup;
    readonly string dir;

    ApplyLab(string origin, TestDatabases cleanup, string dir, SandboxManager manager, PreviewPipeline pipeline, ApplyService service)
    {
        Origin = origin; this.cleanup = cleanup; this.dir = dir; Manager = manager; Pipeline = pipeline; Service = service;
    }

    public string Origin { get; }
    public SandboxManager Manager { get; }
    public PreviewPipeline Pipeline { get; }
    public ApplyService Service { get; }

    public static Task<ApplyLab> CascadeLabAsync(ApplySettings? settings = null) =>
        CreateAsync("cl", origin => CascadeLabSeed.CreateAsync(origin, CascadeLabVariant.Default), settings);

    public static Task<ApplyLab> CustomAsync(string tag, string[] batches, ApplySettings? settings = null) =>
        CreateAsync(tag, async origin =>
        {
            await TestDb.ExecAsync("master", $"CREATE DATABASE [{origin}];");
            await TestDb.ExecAsync(origin, batches);
        }, settings);

    static async Task<ApplyLab> CreateAsync(string tag, Func<string, Task> seed, ApplySettings? settings)
    {
        var origin = TestDb.NewName("apl", tag);
        settings ??= new ApplySettings { ExecuteAsUser = PreviewUserSql.UserName };
        // 원본 스냅샷(origin_pre)은 서비스가 finally에서 지우지만, 실패로 남으면 여기서 지운다(스냅샷 먼저).
        var cleanup = new TestDatabases(origin + settings.OriginSnapshotSuffix, origin + "_base", origin + "_sbx", origin);
        var backup = TestDb.BackupPath(origin);
        cleanup.ContainerFiles.Add(backup);
        var dir = Path.Combine(Path.GetTempPath(), "dbripple-apl", origin);
        try
        {
            await seed(origin);
            // Q30: 원본 준비 단계에서 실행 사용자를 만들어 둔다(테스트 원본이므로 여기서. 적용 서비스는 만들지 않는다).
            await TestDb.ExecAsync(origin, PreviewUserSql.EnsureBatch(await SchemasAsync(origin)));
            var manager = new SandboxManager(new SandboxManagerOptions
            {
                Connections = ServerConnections.SingleServer(TestDb.ConnectionString()),
                OriginDb = origin,
                SandboxDb = origin + "_sbx",
                SnapshotDb = origin + "_base",
                BackupPath = backup,
                ManifestPath = Path.Combine(dir, "manifest.json"),
            }, new TriggerAnalyzer(), TimeProvider.System);
            await manager.RefreshAsync(default);
            var executor = new PreviewExecutor(TestDb.ConnectionString(), new ExecutionSettings { ExecuteAsUser = PreviewUserSql.UserName }, new NetDiffer());
            var store = new PreviewStore(Path.Combine(dir, "previews"), TimeProvider.System);
            var pipeline = new PreviewPipeline(manager, new BatchAnalyzer(), executor, new ChangeCollector(), new CausalResolver(), store, TimeProvider.System);
            var service = new ApplyService(new OriginConnection(TestDb.ConnectionString()), settings, store, manager, new BatchAnalyzer(), new StatementRunner(), new NetDiffer(), TimeProvider.System);
            return new ApplyLab(origin, cleanup, dir, manager, pipeline, service);
        }
        catch
        {
            await cleanup.DisposeAsync();
            throw;
        }
    }

    static async Task<string[]> SchemasAsync(string db)
    {
        await using var conn = await TestDb.OpenAsync(db);
        var rows = await TestDb.RowsAsync(conn, "SELECT DISTINCT s.name FROM sys.tables AS t JOIN sys.schemas AS s ON s.schema_id = t.schema_id WHERE t.is_ms_shipped = 0;");
        return rows.Select(r => (string)r[0]!).ToArray();
    }

    public async Task<PreviewRecord> PreviewAsync(string sql)
    {
        var outcome = await Pipeline.RunAsync(sql, new PreviewOptions(), null, default);
        Assert.False(outcome.IsRejected, string.Join(", ", outcome.Analysis.Rejects.Select(r => r.RuleId)));
        return outcome.Record!;
    }

    public Task<ApplyResult?> ApplyAsync(PreviewRecord record) =>
        Service.ApplyAsync(record.Result.PreviewId, new ApplyRequest { SqlHash = record.Result.SqlHash }, default);

    /// <summary>원본에서 바로(자동 커밋) 실행: 미리보기 뒤 원본이 바뀐 상황을 만든다.</summary>
    public Task ExecOnOriginAsync(params string[] batches) => TestDb.ExecAsync(Origin, batches);

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = await TestDb.OpenAsync(Origin);
        return await TestDb.ScalarAsync<T>(conn, sql);
    }

    public async ValueTask DisposeAsync()
    {
        // [적용]이 샌드박스 재구축을 백그라운드로 시작했으면(SandboxRefreshStarted) 끝날 때까지 기다린 뒤 지운다.
        // 기다리지 않으면 재구축이 지운 뒤의 _sbx를 다시 만들어 dbrt_apl_*_sbx가 남는다(2026-11-12 실측 3개).
        try
        {
            if ((await Manager.GetStatusAsync(default)).State == SandboxState.Building) await Manager.RefreshAsync(default);
        }
        catch (Exception) { } // 재구축 실패여도 정리는 계속한다
        await cleanup.DisposeAsync();
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>[적용] DB 테스트(dbrt_apl_ 기준선). 실행은 테스트 라운드에서.</summary>
public sealed class ApplySqlTests
{
    // 미리보기 뒤 원본을 바꾸는 시나리오용 작은 원본: T(키 있음), Gate(트리거 동작 스위치), Log(트리거의 롤백 뒤 기록).
    static readonly string[] Custom =
    [
        "CREATE TABLE dbo.T (id int NOT NULL PRIMARY KEY, v int NOT NULL);",
        "INSERT INTO dbo.T (id, v) VALUES (1, 1), (2, 5), (3, 20);",
        "CREATE TABLE dbo.Gate (id int NOT NULL PRIMARY KEY, blocked bit NOT NULL);",
        "INSERT INTO dbo.Gate (id, blocked) VALUES (1, 0);",
        "CREATE TABLE dbo.Log (id int IDENTITY(1,1) NOT NULL PRIMARY KEY, msg nvarchar(100) NOT NULL);",
        // Gate.blocked = 1이면 ROLLBACK한 뒤 로그를 남긴다(자동 커밋되어 롤백 뒤 남은 변경이 된다, A22·E13).
        """
        CREATE TRIGGER dbo.tr_T_gate ON dbo.T AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM dbo.Gate WHERE id = 1 AND blocked = 1)
            BEGIN
                ROLLBACK;
                INSERT INTO dbo.Log (msg) VALUES (N'denied');
                RAISERROR (N'gate denied', 16, 1);
            END
        END;
        """,
    ];

    [SqlFact]
    public async Task Cl01_commits_to_origin()
    {
        await using var lab = await ApplyLab.CascadeLabAsync();
        var record = await lab.PreviewAsync("DELETE FROM cl01.A WHERE id = 1;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);
        Assert.Equal(VerificationMode.SnapshotNetdiff, result.Verification.Mode);
        Assert.True(result.Verification.NetSummaryMatch);
        Assert.Empty(result.Verification.Mismatches);
        Assert.True(result.SandboxRefreshStarted);
        Assert.Equal(0, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM cl01.A WHERE id = 1;"));
        Assert.Equal(0, await lab.ScalarAsync<int>($"SELECT COUNT(*) FROM sys.databases WHERE name = N'{lab.Origin}_pre';"));
    }

    [SqlFact]
    public async Task Origin_row_changed_after_preview_is_drift_detected()
    {
        await using var lab = await ApplyLab.CustomAsync("drift", Custom);
        var record = await lab.PreviewAsync("UPDATE dbo.T SET v = v + 1 WHERE id = 1;");
        await lab.ExecOnOriginAsync("UPDATE dbo.T SET v = 100 WHERE id = 1;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.DriftDetected, result!.Status);
        var drift = Assert.Single(result.Verification.DriftRows);
        Assert.Equal(DriftKind.Changed, drift.Kind);
        Assert.Equal(["v"], drift.Columns);
        Assert.Empty(result.Statements);
        Assert.Equal(100, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Preview_row_locked_by_another_session_is_error_without_changing_origin()
    {
        // 다른 세션이 미리보기 행을 잠근 채 [적용]: 드리프트 확인이 LOCK_TIMEOUT(1222)을 맞아도 500이 아니라 롤백한 Error다(2026-11-16).
        var settings = new ApplySettings { Mode = ServerMode.Split, OriginLockTimeoutMs = 500, ExecuteAsUser = PreviewUserSql.UserName };
        await using var lab = await ApplyLab.CustomAsync("lock", Custom, settings);
        var record = await lab.PreviewAsync("UPDATE dbo.T SET v = v + 1 WHERE id = 1;");
        await using var blocker = await TestDb.OpenAsync(lab.Origin);
        await using var tx = (Microsoft.Data.SqlClient.SqlTransaction)await blocker.BeginTransactionAsync();
        await using (var hold = new Microsoft.Data.SqlClient.SqlCommand("UPDATE dbo.T SET v = v WHERE id = 1;", blocker, tx)) await hold.ExecuteNonQueryAsync();

        var result = await lab.ApplyAsync(record);
        await tx.RollbackAsync();

        Assert.Equal(ApplyStatus.Error, result!.Status);
        Assert.Contains("1222", result.Message);
        Assert.Empty(result.Statements);
        Assert.False(result.SandboxRefreshStarted);
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Row_inserted_into_origin_after_preview_is_rolled_back_mismatch()
    {
        await using var lab = await ApplyLab.CustomAsync("mismatch", Custom);
        var record = await lab.PreviewAsync("UPDATE dbo.T SET v = 0 WHERE v > 10;");
        await lab.ExecOnOriginAsync("INSERT INTO dbo.T (id, v) VALUES (4, 50);"); // 새로 WHERE를 만족하는 행: 드리프트 검사가 못 잡는다(§5.3)

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.RolledBackMismatch, result!.Status);
        Assert.Contains(result.Verification.Mismatches, m => m.Kind == MismatchKind.StatementRowCount);
        Assert.Contains(result.Verification.Mismatches, m => m.Kind == MismatchKind.RowUnexpected && m.Table == "dbo.T");
        Assert.False(result.SandboxRefreshStarted);
        Assert.Equal(20, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 3;"));
        Assert.Equal(50, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 4;"));
    }

    [SqlFact]
    public async Task Trigger_rollback_on_origin_is_error_with_residual_committed()
    {
        // CL12형(트리거 ROLLBACK + 롤백 뒤 기록). 미리보기에서는 통과하고 원본에서만 거부되도록 Gate를 미리보기 뒤에 켠다.
        await using var lab = await ApplyLab.CustomAsync("trig", Custom);
        var record = await lab.PreviewAsync("UPDATE dbo.T SET v = 2 WHERE id = 1;");
        await lab.ExecOnOriginAsync("UPDATE dbo.Gate SET blocked = 1 WHERE id = 1;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Error, result!.Status);
        Assert.NotEqual(StatementStatus.Ok, Assert.Single(result.Statements).Status);
        Assert.False(result.Verification.ResidualCheckFailed);
        Assert.Contains(result.Verification.ResidualCommitted, n => n.Table == "dbo.Log" && n.Change == NetChangeKind.Inserted);
        Assert.True(result.SandboxRefreshStarted);
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Force_keyset_commits_with_keyset_verification()
    {
        await using var lab = await ApplyLab.CascadeLabAsync(new ApplySettings { ExecuteAsUser = PreviewUserSql.UserName, ForceKeyset = true });
        var record = await lab.PreviewAsync("DELETE FROM cl01.A WHERE id = 1;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);
        Assert.Equal(VerificationMode.KeysetHash, result.Verification.Mode);
        Assert.Null(result.Verification.NetSummaryMatch);
        Assert.Contains(result.Verification.TableCounts, c => c.Table == "cl01.A" && c.After - c.Before == -1 && c.ExpectedDelta == -1);
        Assert.Contains(KeysetVerifier.Limitation, result.Verification.Limitations);
        Assert.Equal(0, await lab.ScalarAsync<int>($"SELECT COUNT(*) FROM sys.databases WHERE name = N'{lab.Origin}_pre';"));
    }

    // KEYSET_HASH: 미리보기 뒤 원본에서만 켜지는 트리거 분기가 미리보기에 없던 테이블을 행 수 그대로 UPDATE한다.
    static readonly string[] Outside =
    [
        "CREATE TABLE dbo.T (id int NOT NULL PRIMARY KEY, v int NOT NULL);",
        "INSERT INTO dbo.T (id, v) VALUES (1, 1), (2, 5);",
        "CREATE TABLE dbo.Flag (id int NOT NULL PRIMARY KEY, active bit NOT NULL);",
        "INSERT INTO dbo.Flag (id, active) VALUES (1, 0);",
        "CREATE TABLE dbo.Side (id int NOT NULL PRIMARY KEY, n int NOT NULL, doc xml NULL);",
        "INSERT INTO dbo.Side (id, n) VALUES (1, 10);",
        """
        CREATE TRIGGER dbo.tr_T_side ON dbo.T AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM dbo.Flag WHERE id = 1 AND active = 1)
                UPDATE dbo.Side SET n = n + 1 WHERE id = 1;
        END;
        """,
    ];

    [SqlFact]
    public async Task Keyset_hash_catches_same_row_count_update_in_outside_table()
    {
        await using var lab = await ApplyLab.CustomAsync("khash", Outside, new ApplySettings { ExecuteAsUser = PreviewUserSql.UserName, ForceKeyset = true });
        var record = await lab.PreviewAsync("UPDATE dbo.T SET v = 2 WHERE id = 1;");
        await lab.ExecOnOriginAsync("UPDATE dbo.Flag SET active = 1 WHERE id = 1;");   // 실행 전(BEGIN TRAN 전)이라 Flag는 비교에 걸리지 않는다

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.RolledBackMismatch, result!.Status);
        Assert.Equal(VerificationMode.KeysetHash, result.Verification.Mode);
        var m = Assert.Single(result.Verification.Mismatches);
        Assert.Equal(MismatchKind.OutsideTableChanged, m.Kind);
        Assert.Equal("dbo.Side", m.Table);
        Assert.Contains(result.Verification.Limitations, l => l.Contains("dbo.Side.doc(xml)", StringComparison.Ordinal));
        Assert.Equal(10, await lab.ScalarAsync<int>("SELECT n FROM dbo.Side WHERE id = 1;"));
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Keyset_hash_commits_when_outside_tables_are_unchanged()
    {
        await using var lab = await ApplyLab.CustomAsync("khok", Outside, new ApplySettings { ExecuteAsUser = PreviewUserSql.UserName, ForceKeyset = true });
        var record = await lab.PreviewAsync("UPDATE dbo.T SET v = 2 WHERE id = 1;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);
        Assert.Empty(result.Verification.Mismatches);
        Assert.Equal(2, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    // EXEC [적용](2026-11-17): usp_bump가 usp_inner를 부르고 T를 바꾼 뒤 결과 집합 1개를 내고, Flag가 켜져 있으면 5를 돌려준다.
    // 원본 실행 사용자 권한은 ApplyLab이 PreviewUserSql.EnsureBatch로 준다(프로시저마다 GRANT EXECUTE).
    static readonly string[] Proc =
    [
        "CREATE TABLE dbo.T (id int NOT NULL PRIMARY KEY, v int NOT NULL);",
        "INSERT INTO dbo.T (id, v) VALUES (1, 1), (2, 5);",
        "CREATE TABLE dbo.Flag (id int NOT NULL PRIMARY KEY, active bit NOT NULL);",
        "INSERT INTO dbo.Flag (id, active) VALUES (1, 0);",
        "CREATE PROCEDURE dbo.usp_inner AS BEGIN SET NOCOUNT ON; RETURN 0; END;",
        """
        CREATE PROCEDURE dbo.usp_bump @id int AS
        BEGIN
            SET NOCOUNT ON;
            EXEC dbo.usp_inner;
            UPDATE dbo.T SET v = v + 1 WHERE id = @id;
            SELECT v FROM dbo.T WHERE id = @id;
            IF EXISTS (SELECT 1 FROM dbo.Flag WHERE id = 1 AND active = 1) RETURN 5;
            RETURN 0;
        END;
        """,
    ];

    const string ExecBump = "EXEC dbo.usp_bump @id = 1;";

    [SqlFact]
    public async Task Exec_commits_to_origin_after_procedure_checks()
    {
        await using var lab = await ApplyLab.CustomAsync("exec", Proc);
        var record = await lab.PreviewAsync(ExecBump);

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);
        Assert.Empty(result.Verification.Mismatches);
        var st = Assert.Single(result.Statements);
        Assert.Equal((ChangeOperation.Exec, (int?)0, (int?)1), (st.Kind, st.ReturnValue, st.ResultSetCount));
        Assert.Contains(OriginProcedures.Limitation, result.Verification.Limitations);
        Assert.Equal(2, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Exec_without_execute_permission_on_origin_is_precondition_failed()
    {
        await using var lab = await ApplyLab.CustomAsync("exnp", Proc);
        var record = await lab.PreviewAsync(ExecBump);
        await lab.ExecOnOriginAsync($"REVOKE EXECUTE ON OBJECT::[dbo].[usp_bump] FROM [{PreviewUserSql.UserName}];");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.PreconditionFailed, result!.Status);
        Assert.Equal([ApplyPrecondition.ProcExecutePermissionMissing], result.PreconditionFailures);
        Assert.Empty(result.Statements);
        Assert.False(result.SandboxRefreshStarted);
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Exec_with_nested_procedure_altered_after_baseline_is_precondition_failed()
    {
        await using var lab = await ApplyLab.CustomAsync("exdef", Proc);
        var record = await lab.PreviewAsync(ExecBump);
        await lab.ExecOnOriginAsync("ALTER PROCEDURE dbo.usp_inner AS BEGIN SET NOCOUNT ON; UPDATE dbo.T SET v = 100 WHERE id = 2; RETURN 0; END;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal([ApplyPrecondition.ProcDefinitionChanged], result!.PreconditionFailures);
        Assert.Contains("dbo.usp_inner", result.Message);
        Assert.Empty(result.Statements);
        Assert.Equal(5, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 2;"));
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Exec_return_value_different_on_origin_is_rolled_back_mismatch()
    {
        await using var lab = await ApplyLab.CustomAsync("exrv", Proc);
        var record = await lab.PreviewAsync(ExecBump);
        await lab.ExecOnOriginAsync("UPDATE dbo.Flag SET active = 1 WHERE id = 1;");   // 행 변경은 같고 반환 값만 0 → 5

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.RolledBackMismatch, result!.Status);
        var m = Assert.Single(result.Verification.Mismatches);
        Assert.Equal((MismatchKind.ProcReturnValue, "0", "5"), (m.Kind, m.Expected, m.Actual));
        Assert.False(result.SandboxRefreshStarted);
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Exec_signed_after_preview_is_precondition_failed()
    {
        // 모듈 서명은 실행 사용자의 DML 전용 권한 경계를 넘을 수 있다(PR #11 보안 검토).
        await using var lab = await ApplyLab.CustomAsync("exsig", Proc);
        var record = await lab.PreviewAsync(ExecBump);
        var password = "Pw!" + Guid.NewGuid().ToString("N") + "aA1";
        await lab.ExecOnOriginAsync(
            $"CREATE CERTIFICATE dbr_apl_sig ENCRYPTION BY PASSWORD = N'{password}' WITH SUBJECT = N'dbr apl sig';",
            $"ADD SIGNATURE TO dbo.usp_inner BY CERTIFICATE dbr_apl_sig WITH PASSWORD = N'{password}';");

        var result = await lab.ApplyAsync(record);

        Assert.Equal([ApplyPrecondition.ProcSignedNotSupported], result!.PreconditionFailures);
        Assert.Contains("dbo.usp_inner", result.Message);
        Assert.Empty(result.Statements);
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    // PR #11 검토: 프로시저 본문의 비결정 쓰기(DEFAULT 없는 열에 SYSDATETIME·NEWID)와 SCOPE_IDENTITY 반환 값은 [적용] 대조에서 값을 비교하지 않는다.
    static readonly string[] ProcVolatile =
    [
        "CREATE TABLE dbo.T (id int NOT NULL PRIMARY KEY, v int NOT NULL, modified datetime2 NULL);",
        "INSERT INTO dbo.T (id, v) VALUES (1, 1), (2, 5);",
        "CREATE TABLE dbo.Note (id int NOT NULL PRIMARY KEY, tag uniqueidentifier NOT NULL);",
        "CREATE TABLE dbo.Item (id int IDENTITY(1,1) NOT NULL PRIMARY KEY, name nvarchar(20) NOT NULL);",
        "INSERT INTO dbo.Item (name) VALUES (N'a');",
        """
        CREATE PROCEDURE dbo.usp_touch @id int AS
        BEGIN
            SET NOCOUNT ON;
            UPDATE dbo.T SET v = v + 1, modified = SYSDATETIME() WHERE id = @id;
            INSERT INTO dbo.Note (id, tag) VALUES (@id, NEWID());
            RETURN 0;
        END;
        """,
        """
        CREATE PROCEDURE dbo.usp_add @name nvarchar(20) AS
        BEGIN
            SET NOCOUNT ON;
            INSERT INTO dbo.Item (name) VALUES (@name);
            RETURN CAST(SCOPE_IDENTITY() AS int);
        END;
        """,
        // PR #11 2차 검토(2026-11-17): 변수를 거친 비결정 쓰기, 비결정 쓰기 옆의 데이터 상태 코드, 다른 문장의 결정적 쓰기.
        "CREATE TABLE dbo.Cfg (id int NOT NULL PRIMARY KEY, at datetime2 NOT NULL);",
        "INSERT INTO dbo.Cfg (id, at) VALUES (1, '2020-01-01');",
        """
        CREATE PROCEDURE dbo.usp_stamp @id int AS
        BEGIN
            SET NOCOUNT ON;
            DECLARE @now datetime2 = SYSDATETIME();
            UPDATE dbo.T SET v = v + 1, modified = @now WHERE id = @id;
            RETURN 0;
        END;
        """,
        """
        CREATE PROCEDURE dbo.usp_note_status @id int AS
        BEGIN
            SET NOCOUNT ON;
            INSERT INTO dbo.Note (id, tag) VALUES (@id, NEWID());
            DECLARE @status int;
            SELECT @status = v FROM dbo.T WHERE id = 2;
            RETURN @status;
        END;
        """,
    ];

    [SqlFact]
    public async Task Exec_with_nondeterministic_writes_commits()
    {
        await using var lab = await ApplyLab.CustomAsync("exnd", ProcVolatile);
        var record = await lab.PreviewAsync("EXEC dbo.usp_touch @id = 1;");
        Assert.Contains(record.RowChanges, rc => rc.Volatile.Any(v => v is { Column: "modified", Reason: VolatileReason.StatementFunction }));
        Assert.Contains(record.RowChanges, rc => rc.Volatile.Any(v => v is { Column: "tag", Reason: VolatileReason.StatementFunction }));

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);
        Assert.Empty(result.Verification.Mismatches);
        Assert.Contains("dbo.T.modified", result.Verification.VolatileIgnored);
        Assert.Contains("dbo.Note.tag", result.Verification.VolatileIgnored);
        Assert.Equal(2, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Note WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Exec_returning_scope_identity_commits_although_sandbox_identity_differs()
    {
        await using var lab = await ApplyLab.CustomAsync("exid", ProcVolatile);
        await lab.PreviewAsync("EXEC dbo.usp_add @name = N'b';");                 // 샌드박스 IDENTITY 2를 소비(롤백해도 돌아오지 않음)
        var record = await lab.PreviewAsync("EXEC dbo.usp_add @name = N'b';");    // 미리보기 반환 값 3
        Assert.Equal(3, Assert.Single(record.Result.Statements).ReturnValue);
        Assert.Contains(record.Result.Warnings, w => w.RuleId == AnalysisRules.WarnProcNondeterministicReturn);

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);                     // 원본 반환 값 2: NULL 여부만 대조
        Assert.Equal(2, Assert.Single(result.Statements).ReturnValue);
        Assert.Empty(result.Verification.Mismatches);
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Item WHERE name = N'b';"));
    }

    [SqlFact]
    public async Task Exec_with_nondeterministic_write_through_variable_commits()
    {
        // DECLARE @now = SYSDATETIME(); UPDATE … SET modified = @now 도 비결정 쓰기로 표시되어 값 대조에서 빠진다(예전에는 ROW_VALUE로 롤백).
        await using var lab = await ApplyLab.CustomAsync("exvar", ProcVolatile);
        var record = await lab.PreviewAsync("EXEC dbo.usp_stamp @id = 1;");
        Assert.Contains(record.RowChanges, rc => rc.Volatile.Any(v => v is { Column: "modified", Reason: VolatileReason.StatementFunction }));

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.Committed, result!.Status);
        Assert.Empty(result.Verification.Mismatches);
        Assert.Contains("dbo.T.modified", result.Verification.VolatileIgnored);
        Assert.Equal(2, await lab.ScalarAsync<int>("SELECT v FROM dbo.T WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Exec_status_code_from_data_is_compared_exactly_next_to_nondeterministic_write()
    {
        // 본문에 NEWID 쓰기가 있어도 RETURN @status(데이터로 정해짐)는 그대로 비교한다(예전에는 NULL 여부만 봐서 커밋됐다).
        await using var lab = await ApplyLab.CustomAsync("exst", ProcVolatile);
        var record = await lab.PreviewAsync("EXEC dbo.usp_note_status @id = 1;");
        Assert.Equal(5, Assert.Single(record.Result.Statements).ReturnValue);
        Assert.DoesNotContain(record.Result.Warnings, w => w.RuleId == AnalysisRules.WarnProcNondeterministicReturn);
        await lab.ExecOnOriginAsync("UPDATE dbo.T SET v = 6 WHERE id = 2;");   // 행 변경(Note 1행)은 같고 상태 코드만 5 → 6

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.RolledBackMismatch, result!.Status);
        var m = Assert.Single(result.Verification.Mismatches);
        Assert.Equal((MismatchKind.ProcReturnValue, "5", "6"), (m.Kind, m.Expected, m.Actual));
        Assert.Equal(0, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Note WHERE id = 1;"));
    }

    [SqlFact]
    public async Task Deterministic_write_by_other_statement_to_volatile_column_is_compared_by_value()
    {
        // usp_touch가 T.modified에 SYSDATETIME을 쓰지만(id=1), 2번 문장이 id=2에 쓴 값은 Cfg에서 온 결정적 값이다.
        // 2026-12-10(PR #58): BatchAnalyzer.DropOverwrittenMarks가 같은 (테이블, 열)에 결정적 쓰기가 섞이면 행을 가리지 않고
        // 예상값 표시를 지우므로, id=2의 결정적 불일치와 함께 id=1의 SYSDATETIME 쓰기도 엄격 비교한다(다른 열 dbo.Note.tag 표시는 유지).
        await using var lab = await ApplyLab.CustomAsync("exrow", ProcVolatile);
        var record = await lab.PreviewAsync("EXEC dbo.usp_touch @id = 1; UPDATE dbo.T SET modified = (SELECT at FROM dbo.Cfg WHERE id = 1) WHERE id = 2;");
        Assert.DoesNotContain(record.RowChanges, rc => rc.Volatile.Any(v => v.Column == "modified"));
        Assert.Contains(record.RowChanges, rc => rc.Volatile.Any(v => v is { Column: "tag", Reason: VolatileReason.StatementFunction }));
        Assert.Contains(record.Result.Warnings, w => w.RuleId == AnalysisRules.WarnNondeterministicFunction && w.Message.Contains("dbo.T.modified"));
        await lab.ExecOnOriginAsync("UPDATE dbo.Cfg SET at = '2030-01-01' WHERE id = 1;");

        var result = await lab.ApplyAsync(record);

        Assert.Equal(ApplyStatus.RolledBackMismatch, result!.Status);
        Assert.DoesNotContain("dbo.T.modified", result.Verification.VolatileIgnored);
        Assert.Contains("dbo.Note.tag", result.Verification.VolatileIgnored);
        Assert.Equal(2, result.Verification.Mismatches.Count);
        Assert.Contains(result.Verification.Mismatches, m => m is { Kind: MismatchKind.RowValue, Table: "dbo.T", Column: "modified", Key.Values: ["1"] });
        Assert.Contains(result.Verification.Mismatches, m => m is { Kind: MismatchKind.RowValue, Table: "dbo.T", Column: "modified", Key.Values: ["2"] });
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.T WHERE id = 1 AND modified IS NULL;"));
        Assert.Equal(1, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.T WHERE id = 2 AND modified IS NULL;"));
        Assert.Equal(0, await lab.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.Note WHERE id = 1;"));
    }
}
#endif
