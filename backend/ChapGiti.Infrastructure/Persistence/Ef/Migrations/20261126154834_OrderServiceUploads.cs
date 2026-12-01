using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChapGiti.Infrastructure.Persistence.Ef.Migrations
{
    /// <inheritdoc />
    public partial class OrderServiceUploads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "mime",
                table: "Ticket_Attachments",
                type: "varchar(128)",
                unicode: false,
                maxLength: 128,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(32)",
                oldUnicode: false,
                oldMaxLength: 32);
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.Settings WHERE [key]='services')
                BEGIN
                    DECLARE @services nvarchar(max)=(SELECT [value] FROM dbo.Settings WITH(UPDLOCK,HOLDLOCK) WHERE [key]='services');
                    IF ISJSON(@services)<>1 OR LEFT(LTRIM(@services),1)<>'[' THROW 51134,'Invalid service catalog.',1;
                    IF EXISTS (SELECT 1 FROM OPENJSON(@services) WHERE (JSON_VALUE(value,'$.id')='132b3a11-52d5-4a58-8d2b-000000000007' OR JSON_VALUE(value,'$.slug')='booklet-printing') AND (JSON_VALUE(value,'$.id')<>'132b3a11-52d5-4a58-8d2b-000000000007' OR JSON_VALUE(value,'$.slug')<>'booklet-printing')) THROW 51135,'Booklet service identity collision.',1;
                    IF EXISTS (SELECT 1 FROM OPENJSON(@services) s CROSS APPLY OPENJSON(s.value,'$.aliases') a WHERE a.value='booklet-printing') THROW 51135,'Booklet service alias collision.',1;
                    IF NOT EXISTS (SELECT 1 FROM OPENJSON(@services) WHERE JSON_VALUE(value,'$.id')='132b3a11-52d5-4a58-8d2b-000000000007')
                        UPDATE dbo.Settings SET [value]=JSON_MODIFY(@services,'append $',JSON_QUERY(N'{"slug":"booklet-printing","title":"چاپ جزوه","subtitle":"جزوه‌های آموزشی و دانشجویی","icon":"book","description":"برای کلاس، دوره یا آموزش سازمانی، فایل Word یا PDF جزوه را بفرستید و قطع، کاغذ، تعداد صفحات و صحافی را انتخاب کنید.","features":["چاپ رنگی یا سیاه‌وسفید","انتخاب قطع و تیراژ","بررسی فایل پیش از تولید"],"color":"blue","id":"132b3a11-52d5-4a58-8d2b-000000000007","fullDescription":"از جزوهٔ دانشگاهی و کمک‌آموزشی تا راهنمای یک دوره، مشخصات را از گزینه‌های فعال چاپخانه انتخاب کنید. فایل اولیه می‌تواند Word باشد. چاپ پس از بررسی PDF نهایی و تأیید شرایط شما آغاز می‌شود.","image":"","sections":[],"seoTitle":"چاپ جزوه دانشجویی و آموزشی | چاپ گیتی","seoDescription":"سفارش چاپ جزوه دانشجویی، آموزشی و سازمانی با انتخاب کاغذ و صحافی. فایل Word یا PDF خود را برای بررسی و اعلام قیمت ارسال کنید.","displayOrder":6,"active":true,"version":1,"aliases":[]}')) WHERE [key]='services';
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Keep administered service content. Refuse a narrowing that could discard a MIME value.
            migrationBuilder.Sql("IF EXISTS(SELECT 1 FROM dbo.Ticket_Attachments WHERE DATALENGTH(mime)>32) THROW 51136, 'Existing MIME values require the wider column.',1;");
            migrationBuilder.AlterColumn<string>(
                name: "mime",
                table: "Ticket_Attachments",
                type: "varchar(32)",
                unicode: false,
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(128)",
                oldUnicode: false,
                oldMaxLength: 128);
        }
    }
}
