using ChapGiti.Application.Common;
using ChapGiti.Domain.Common;
using ChapGiti.Infrastructure.Security;
using Microsoft.Data.SqlClient;

namespace ChapGiti.SqlAcceptanceTests;

internal static partial class EfActivationAcceptance
{
    // Use the release maintenance entry point for an in-place upgrade of real pre-004 rows.
    public static async Task<int> RunPre004Upgrade()
    {
        Directory.CreateDirectory(Artifacts);
        var checks = new AcceptanceChecks();
        var db = new IsolatedDatabase();
        try
        {
            await db.Create();
            foreach (var file in Directory.GetFiles("backend/ChapGiti.Infrastructure/Persistence/Migrations", "*.sql").Order().Take(3))
                db.Stage(Path.GetFileName(file));
            await db.Migrate();

            const string email = "old-key@upgrade.invalid", phone = "09100000047";
            var password = Guid.NewGuid().ToString("N") + "A!";
            var hash = new PasswordHasher().Hash(password);
            var now = Input.Now();
            var customer = Guid.NewGuid().ToString();
            var order = Guid.NewGuid().ToString();
            var ticket = Guid.NewGuid().ToString();
            var message = Guid.NewGuid().ToString();
            await db.Write("INSERT dbo.Admin_Users(email,password_hash,created_at) VALUES(@p0,@p1,@p2)", email, hash, now);
            await db.Write("INSERT dbo.Admin_Usernames(username,email) VALUES('admin',@p0)", email);
            await db.Write("INSERT dbo.Customer_Registrations(id,phone,first_name,last_name,phone_verified,created_at,updated_at) VALUES(@p0,@p1,N'Old',N'Customer',1,@p2,@p2)", customer, phone, now);
            await db.Write("INSERT dbo.Customer_Accounts VALUES(@p0,@p1,@p2,@p3)", phone, customer, hash, now);
            await db.Write("INSERT dbo.Orders(id,code,customer,phone,title,service,spec,estimate,final_price,status,created_at,updated_at,customer_id) VALUES(@p0,@p1,'Old Customer',@p2,'Old book','book-printing',N'{}',440000,431000,'confirmed',@p3,@p3,@p4)", order, Guid.NewGuid().ToString("N")[..20], phone, now, customer);
            await db.Write("INSERT dbo.Tickets VALUES(@p0,@p1,N'Legacy general','open',@p2,@p2)", ticket, customer, now);
            await db.Write("INSERT dbo.Ticket_Messages VALUES(@p0,@p1,'customer',N'Legacy message',@p2)", message, ticket, now);
            await db.Write("INSERT dbo.Settings VALUES(N'upgrade-preserve',N'original')");

            var serverCheck = await File.ReadAllTextAsync("deploy/sql/verify-admin-v2.sql");
            await db.Write("DECLARE @after bit=0; " + serverCheck);
            checks.Check(true, "read-only release check accepts a pre-004 catalog without a CMS override");
            const string originalServices = """[{"id":"custom","slug":"custom-print","active":true,"title":"Existing service"}]""";
            await db.Write("INSERT dbo.Settings VALUES(N'services',@p0)", originalServices);
            await db.Write("DECLARE @after bit=0; " + serverCheck);
            checks.Check(true, "read-only release check accepts custom services before upgrade");
            await using (var store = db.Store())
            {
                await db.Guard(store);
                try
                {
                    await store.Transaction<bool>(async () =>
                    {
                        await store.Execute("""UPDATE dbo.Settings SET [value]=N'[{"slug":"booklet-printing"}]' WHERE [key]='services'""");
                        await store.Execute("DECLARE @after bit=0; " + serverCheck);
                        return true;
                    });
                    throw new InvalidOperationException("Booklet identity collision was accepted.");
                }
                catch (SqlException e) when (e.Number == 51221)
                {
                    checks.Check(true, "release check rejects a colliding booklet slug even if its historical id is null");
                }
            }

            const string legacyHistory = "SELECT (SELECT name,checksum,applied_at FROM dbo.Schema_Migrations WHERE name<'004' ORDER BY name FOR JSON PATH) records";
            var originalHistory = (await db.Read(legacyHistory))!.Str("records");
            var preflight = await Command(db, "--check");
            checks.Check(preflight.ExitCode != 0 && preflight.Output.Contains("[MIGRATION_REQUIRED] Pending legacy SQL: 004_administrator_login_email.sql"), "startup identifies 004 as first pending migration before attempting administrator login");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Schema_Migrations WHERE COL_LENGTH('dbo.Admin_Users','effective_email') IS NULL AND OBJECT_ID('dbo.__EFMigrationsHistory') IS NULL"))!.Num("n") == 3, "preflight leaves pre-004 history and schema intact");

            var migrated = await Command(db, "--migrate");
            checks.Check(migrated.ExitCode == 0, "official migration command upgrades 001-003 directly to latest schema");
            await VerifySchema(db, checks);
            checks.Check((await db.Read("SELECT COUNT(*) n FROM sys.computed_columns WHERE object_id=OBJECT_ID('dbo.Admin_Users') AND name='effective_email' AND is_persisted=1"))!.Num("n") == 1, "effective_email is a persisted computed column");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Admin_Users a JOIN dbo.Admin_Usernames n ON a.email=n.email WHERE n.username='admin' AND a.email=@p0 AND a.password_hash=@p1 AND a.login_email IS NULL AND a.effective_email=@p0", email, hash))!.Num("n") == 1, "legacy admin keeps its login identity and password hash, with fallback to original email");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Customer_Registrations r JOIN dbo.Customer_Accounts a ON a.phone=r.phone WHERE r.id=@p0 AND r.phone=@p1 AND a.password_hash=@p2 AND r.phone_verified=1",customer,phone,hash))!.Num("n") == 1, "verified legacy customer and password hash are preserved");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Orders WHERE id=@p0 AND customer_id=@p1 AND status='confirmed' AND estimate=440000 AND final_price=431000 AND workflow_version=1",order,customer))!.Num("n") == 1, "historical prices, approval and owner remain intact");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Tickets t JOIN dbo.Ticket_Messages m ON m.ticket_id=t.id WHERE t.id=@p0 AND t.customer_id=@p1 AND t.order_id IS NULL AND m.id=@p2 AND m.message=N'Legacy message' AND m.read_at IS NULL",ticket,customer,message))!.Num("n") == 1, "historical general ticket and original unread message survive");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Settings WHERE [key]=N'upgrade-preserve' AND [value]=N'original'"))!.Num("n") == 1, "unrelated setting survives");
            checks.Check((await db.Read(legacyHistory))!.Str("records") == originalHistory, "historical migration timestamps and checksums survive");
            checks.Check((await db.Read("SELECT COL_LENGTH('dbo.Ticket_Attachments','mime') width"))!.Num("width") == 128, "current attachment schema is active");

            await db.Write("DECLARE @after bit=1; " + serverCheck);
            checks.Check(true, "read-only release post-check validates actual administrator email, MIME width and booklet");
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Settings s CROSS APPLY OPENJSON(s.[value]) e WHERE s.[key]='services' AND JSON_VALUE(e.value,'$.id')='custom' AND JSON_VALUE(e.value,'$.title')='Existing service'"))!.Num("n") == 1, "booklet addition preserves the original custom service");
            // Simulate schema/history drift only inside the owned fixture transaction.
            await using (var store = db.Store())
            {
                await db.Guard(store);
                try
                {
                    await store.Transaction<bool>(async () =>
                    {
                        await store.Execute("ALTER TABLE dbo.Ticket_Attachments ALTER COLUMN mime varchar(32) NOT NULL");
                        await store.Execute("DECLARE @after bit=0; " + serverCheck);
                        return true;
                    });
                    throw new InvalidOperationException("A completed history concealed a narrow MIME column.");
                }
                catch (SqlException e) when (e.Number == 51216)
                {
                    checks.Check(true, "read-only Before gate rejects a completed history with an incompatible MIME column");
                }
            }
            var history = await Snapshot(db, includeFeatures: true);
            checks.Check((await Command(db, "--migrate")).ExitCode == 0 && (await Command(db, "--check")).ExitCode == 0, "repeat maintenance succeeds and reports no pending migrations");
            var again = await Snapshot(db, includeFeatures: true);
            checks.Check(history.Count == again.Count && history.All(x => again[x.Key] == x.Value), "repeat maintenance preserves recorded data, checksums and history timestamps");

            await using var host = await AcceptanceHost.Start(db);
            using var admin = host.Client();
            using var owner = host.Client();
            await checks.Request(admin,"POST","auth/login",new { username = "admin", password });
            await checks.Request(owner,"POST","customer/login",new { phone, password });
            await checks.Request(admin,"GET","admin/tickets/"+ticket);
            await checks.Request(owner,"GET","tickets/"+ticket);
            await checks.Request(owner,"GET","admin/tickets/"+ticket,expected:401);

            const string profileEmail = "changed-only-in-test@upgrade.invalid";
            await db.Write("UPDATE dbo.Admin_Users SET login_email=@p1 WHERE email=@p0", email, profileEmail);
            checks.Check((await db.Read("SELECT COUNT(*) n FROM dbo.Admin_Users a JOIN dbo.Admin_Usernames n ON a.email=n.email WHERE a.email=@p0 AND a.effective_email=@p1 AND n.username='admin' AND password_hash=@p2", email, profileEmail, hash))!.Num("n") == 1,"profile email override preserves the historical key and fixed username");
            try
            {
                await db.Write("INSERT dbo.Admin_Users(email,password_hash,created_at) VALUES(@p0,@p1,@p2)", profileEmail, hash, now);
                throw new InvalidOperationException("Duplicate effective email was accepted.");
            }
            catch (SqlException e) when (e.Number is 2601 or 2627)
            {
                checks.Check(true,"database rejects duplicate effective email across original and edited addresses");
            }
            using var anotherSession = host.Client();
            await checks.Request(anotherSession,"POST","auth/login",new { username = "admin", password });
        }
        finally { await db.DisposeAsync(); }
        checks.Check(db.Removed, "owned disposable upgrade database was closed and removed");
        Console.WriteLine($"{checks.Passed.Count} pre-004 to latest SQL checks passed.");
        return 0;
    }
}
