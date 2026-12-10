using System.Text.RegularExpressions;

namespace ChapGiti.Infrastructure.Storage;

public sealed class PrivateFileStore : IPrivateFileStore
{
    private readonly string root;

    public PrivateFileStore(IConfiguration configuration)
    {
        var configured = configuration["Storage:Root"];
        if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured))
            throw new InvalidOperationException("Storage:Root must be an absolute private directory.");
        root = Path.GetFullPath(configured);
        Directory.CreateDirectory(root);
    }

    private string PdfPath(string key)
    {
        if (!Regex.IsMatch(key, @"^[a-f0-9-]{36}/[a-f0-9-]{36}\.(?:pdf|docx?|psd|zip|png|jpe?g|webp)$"))
            throw new RuleViolation("شناسه فایل معتبر نیست.");
        return Path.Combine(root, "uploads", key.Replace('/', Path.DirectorySeparatorChar));
    }

    private string TicketPath(string id) => Guid.TryParseExact(id, "D", out _) ? Path.Combine(root, "ticket-files", id) : throw new RuleViolation("شناسهٔ پیوست معتبر نیست.");
    public Task<Stream> OpenTicketFile(string id) => Task.FromResult(OpenDownload(TicketPath(id)));
    public Task<Stream> OpenOrderFile(string key) => Task.FromResult(OpenDownload(PdfPath(key)));
    public Task WriteTicketUpload(string id, IUploadContent source, int bytes) => Write(TicketPath(id), output => source.CopyTo(output, bytes));
    public Task WriteOrderUpload(string key, IUploadContent source, int bytes) => Write(PdfPath(key), output => source.CopyTo(output, bytes));

    private static Stream OpenDownload(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan); }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { throw new UseCaseException(ErrorKind.NotFound,"فایل موردنظر در حال حاضر در دسترس نیست. لطفاً با پشتیبانی تماس بگیرید.",code:"PRIVATE_FILE_MISSING"); }
    }
    public Task<byte[]> ReadTicketFile(string id) => Read(TicketPath(id));
    public Task WriteTicketFile(string id, byte[] bytes) => Write(TicketPath(id),bytes);
    public void DeleteTicketFile(string id) => File.Delete(TicketPath(id));

    private string ImagePath(string id)
    {
        if (!Guid.TryParseExact(id, "D", out _))
            throw new UseCaseException(ErrorKind.NotFound, "تصویر پیدا نشد.");
        return Path.Combine(root, "banner-assets", id);
    }

    private static async Task<byte[]> Read(string path)
    {
        if (!File.Exists(path))
            throw new UseCaseException(ErrorKind.NotFound, "فایل موردنظر در حال حاضر در دسترس نیست. لطفاً با پشتیبانی تماس بگیرید.");
        return await File.ReadAllBytesAsync(path);
    }

    private static Task Write(string path, byte[] bytes) => Write(path, output => output.WriteAsync(bytes).AsTask());

    private static async Task Write(string path, Func<Stream, Task> copy)
    {

        // CreateNew must never overwrite an earlier attachment. Only remove a file
        // created by this call when a partial write fails.
        var created = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            await copy(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (created) File.Delete(path);
            throw new UseCaseException(ErrorKind.Unavailable,"در ذخیره فایل مشکلی ایجاد شده است. لطفاً دوباره تلاش کنید. در صورت تکرار، با پشتیبانی تماس بگیرید.",code:"PRIVATE_STORAGE_UNAVAILABLE");
        }
        catch
        {
            if(created) File.Delete(path);
            throw;
        }
    }

    public Task<byte[]> ReadPdf(string key) => Read(PdfPath(key));
    public Task<byte[]> ReadImage(string id) => Read(ImagePath(id));
    public Task WritePdf(string key, byte[] bytes) => Write(PdfPath(key), bytes);
    public Task WriteImage(string id, byte[] bytes) => Write(ImagePath(id), bytes);
    public void DeletePdf(string key) => File.Delete(PdfPath(key));
    public void DeleteImage(string id) => File.Delete(ImagePath(id));
}
