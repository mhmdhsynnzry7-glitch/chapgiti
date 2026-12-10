namespace ChapGiti.Application.Abstractions;

public interface IPrivateFileStore
{
    async Task<Stream> OpenTicketFile(string id) => new MemoryStream(await ReadTicketFile(id), writable:false);
    async Task<Stream> OpenOrderFile(string key) => new MemoryStream(await ReadPdf(key), writable:false);
    async Task WriteTicketUpload(string id, IUploadContent source, int bytes) => await WriteTicketFile(id, await source.Read(bytes));
    async Task WriteOrderUpload(string key, IUploadContent source, int bytes) => await WritePdf(key, await source.Read(bytes));
    Task<byte[]> ReadTicketFile(string id);
    Task WriteTicketFile(string id, byte[] bytes);
    void DeleteTicketFile(string id);
    Task<byte[]> ReadPdf(string key);
    Task<byte[]> ReadImage(string id);
    Task WritePdf(string key, byte[] bytes);
    Task WriteImage(string id, byte[] bytes);
    void DeletePdf(string key);
    void DeleteImage(string id);
}
