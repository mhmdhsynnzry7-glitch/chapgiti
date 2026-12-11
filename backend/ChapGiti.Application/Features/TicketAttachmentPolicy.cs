using ChapGiti.Domain.Printing;
using System.Security.Cryptography;

namespace ChapGiti.Application.Features;

public sealed record TicketAttachmentPolicy(int MaxFiles = 3, int MaxBytes = PrivateDocumentFormat.MaxBytes)
{
    public static TicketAttachmentPolicy Default { get; } = new();
    private static string Persian(long value) => string.Concat(value.ToString("N0",System.Globalization.CultureInfo.InvariantCulture)
        .Select(c=>c is >= '0' and <= '9' ? (char)('۰'+c-'0') : '٬'));

    internal async Task<List<TicketUpload>> Prepare(IReadOnlyList<IUploadContent> uploads)
    {
        if (uploads.Count > MaxFiles)
            throw new UseCaseException(ErrorKind.Invalid,"در هر ارسال می‌توانید حداکثر "+Persian(MaxFiles)+" فایل بارگذاری کنید.", code:"TICKET_ATTACHMENT_COUNT");
        if (uploads.All(u=>u.Length.HasValue) && uploads.Sum(u=>(decimal)u.Length!.Value) > (long)MaxFiles * MaxBytes)
            throw new UseCaseException(ErrorKind.TooLarge,"مجموع حجم فایل‌های انتخاب‌شده بیشتر از "+Persian((long)MaxFiles * MaxBytes / 1048576)+" مگابایت است. حجم مدارک را کاهش دهید یا با پشتیبانی تماس بگیرید.",code:"UPLOAD_TOTAL_TOO_LARGE");
        var files = new List<TicketUpload>();
        foreach (var upload in uploads)
        {
            var name = Uri.UnescapeDataString(upload.EncodedFileName ?? "").Trim();
            if(name.Length is 0 or >160 || name.Any(c => char.IsControl(c) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format && c!='\u200c' || "<>:/\\|\"?*".Contains(c)))
                throw new UseCaseException(ErrorKind.Invalid,"نام پیوست معتبر نیست.",code:"TICKET_ATTACHMENT_NAME");
            if (upload.Length is long length && length > MaxBytes)
                throw new UseCaseException(ErrorKind.TooLarge,"حجم فایل انتخاب‌شده بیش از حد مجاز است. حداکثر حجم هر فایل "+Persian(MaxBytes/1048576)+" مگابایت است. لطفاً فایل را فشرده کرده و با فرمت ZIP ارسال کنید. اگر همچنان حجم آن زیاد است، با پشتیبانی تماس بگیرید.",code:"TICKET_ATTACHMENT_TOO_LARGE");
            byte[] bytes;
            try { bytes = await upload.Read(MaxBytes); }
            catch (UseCaseException e) when(e.Kind==ErrorKind.TooLarge) { throw new UseCaseException(ErrorKind.TooLarge,"حجم پیوست بیش از حد مجاز است.",code:"TICKET_ATTACHMENT_TOO_LARGE"); }
            var extension = Path.GetExtension(name).ToLowerInvariant();
            // Browser-supplied MIME is advisory. Store the type verified from the filename and file structure.
            if (!PrivateDocumentFormat.Types.TryGetValue(extension, out var verifiedMime) ||
                !PrivateDocumentFormat.IsValid(bytes, extension))
                throw new UseCaseException(ErrorKind.Invalid, "فرمت یا محتوای فایل انتخاب‌شده معتبر نیست. لطفاً یک فایل سالم از فرمت‌های مجاز انتخاب کنید.", code:"TICKET_ATTACHMENT_INVALID_TYPE");
            files.Add(new(name, verifiedMime, upload, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
        }
        return files;
    }
}
internal sealed record TicketUpload(string Name, string Mime, IUploadContent Source, int Size, string Digest);
