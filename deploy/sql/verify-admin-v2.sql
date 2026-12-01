-- Read-only supplement to check-target.ps1. Reuses its already verified open connection.
SET NOCOUNT ON;
DECLARE @alreadyApplied bit=0, @attachmentsApplied bit=0, @adminEmailApplied bit=0;
IF OBJECT_ID(N'dbo.__EFMigrationsHistory',N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
        SELECT @uploads=1 FROM dbo.__EFMigrationsHistory WHERE MigrationId=''20261126154834_OrderServiceUploads'';
        SELECT @attachments=1 FROM dbo.__EFMigrationsHistory WHERE MigrationId=''20261124131104_TicketMessageAttachments'';',
        N'@uploads bit OUTPUT,@attachments bit OUTPUT', @uploads=@alreadyApplied OUTPUT,@attachments=@attachmentsApplied OUTPUT;
IF OBJECT_ID(N'dbo.Schema_Migrations',N'U') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT @found=1 FROM dbo.Schema_Migrations WHERE name=''004_administrator_login_email.sql''',
        N'@found bit OUTPUT', @found=@adminEmailApplied OUTPUT;

IF @after=1 OR @alreadyApplied=1 OR @attachmentsApplied=1
BEGIN
    DECLARE @expectedMimeWidth int=CASE WHEN @after=1 OR @alreadyApplied=1 THEN 128 ELSE 32 END;
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.Ticket_Attachments')
                   AND name=N'mime' AND TYPE_NAME(system_type_id)=N'varchar' AND max_length=@expectedMimeWidth AND is_nullable=0)
        THROW 51216, 'Ticket attachment MIME type, width or nullability differs from migration history.', 1;
END;
IF @after=1 OR @adminEmailApplied=1
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.computed_columns WHERE object_id=OBJECT_ID(N'dbo.Admin_Users')
                   AND name=N'effective_email' AND is_persisted=1
                   AND LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(definition,N'[',N''),N']',N''),N' ',N''),N'(',N''),N')',N''))=N'isnulllogin_email,email')
        THROW 51217, 'Persisted administrator effective email is missing.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.Admin_Users') AND i.name=N'UX_AdminUsers_EffectiveEmail'
                   AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
                   AND INDEX_COL(N'dbo.Admin_Users',i.index_id,1)=N'effective_email'
                   AND INDEX_COL(N'dbo.Admin_Users',i.index_id,2) IS NULL)
        THROW 51218, 'Administrator effective email unique index is missing or incompatible.', 1;
END;

IF OBJECT_ID(N'dbo.Settings',N'U') IS NULL RETURN;
DECLARE @services nvarchar(max);
EXEC sys.sp_executesql N'SELECT @json=[value] FROM dbo.Settings WHERE [key]=''services''', N'@json nvarchar(max) OUTPUT', @json=@services OUTPUT;
-- The application supplies its built-in catalog when no services override exists.
IF @services IS NULL RETURN;
IF ISJSON(@services)<>1 OR LEFT(LTRIM(@services),1)<>N'['
    THROW 51219, 'Invalid saved services JSON array. Review the existing catalog before maintenance.', 1;
DECLARE @id nvarchar(36)=N'132b3a11-52d5-4a58-8d2b-000000000007', @slug nvarchar(64)=N'booklet-printing';
IF EXISTS (SELECT 1 FROM OPENJSON(@services) s WHERE s.[type]<>5)
    THROW 51220, 'Invalid saved service entry.', 1;
IF (SELECT COUNT(*) FROM OPENJSON(@services) s WHERE JSON_VALUE(s.value,'$.id')=@id)>1
    OR EXISTS (SELECT 1 FROM OPENJSON(@services) s WHERE ISNULL(JSON_VALUE(s.value,'$.id'),'')<>@id AND
        (JSON_VALUE(s.value,'$.slug')=@slug OR EXISTS (SELECT 1 FROM OPENJSON(s.value,'$.aliases') a WHERE a.value=@slug)))
    THROW 51221, 'Booklet identity, slug or alias collision. Review without overwriting content.', 1;
IF @alreadyApplied=0 AND EXISTS (SELECT 1 FROM OPENJSON(@services) s WHERE JSON_VALUE(s.value,'$.id')=@id
        AND (ISNULL(JSON_VALUE(s.value,'$.slug'),'')<>@slug OR EXISTS (SELECT 1 FROM OPENJSON(s.value,'$.aliases') a WHERE a.value=@slug)))
    THROW 51222, 'Existing booklet identity conflicts with the pending migration.', 1;
IF (@after=1 OR @alreadyApplied=1) AND NOT EXISTS (SELECT 1 FROM OPENJSON(@services) s WHERE JSON_VALUE(s.value,'$.id')=@id
        AND JSON_VALUE(s.value,'$.active')='true' AND (JSON_VALUE(s.value,'$.slug')=@slug
        OR EXISTS (SELECT 1 FROM OPENJSON(s.value,'$.aliases') a WHERE a.value=@slug)))
    THROW 51223, 'Public booklet route is absent or inactive in the saved catalog.', 1;
