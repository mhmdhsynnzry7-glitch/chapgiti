using ChapGiti.Application.Abstractions;
using ChapGiti.Application.Common;

namespace ChapGiti.Api.Http;

internal sealed class FormUploadContent(IFormFile file,CancellationToken cancellation) : IUploadContent
{
    public string? ContentType=>file.ContentType;
    public string? EncodedFileName=>Uri.EscapeDataString(file.FileName);
    public long? Length => file.Length;
    public string OrderCode=>"";
    public async Task CopyTo(Stream destination, int maximumBytes)
    {
        if (file.Length <= 0 || file.Length > maximumBytes) throw new UseCaseException(ErrorKind.TooLarge,"حجم فایل خارج از محدوده مجاز است.");
        await file.CopyToAsync(destination, cancellation);
    }
    public async Task<byte[]> Read(int maximumBytes)
    {
        if(file.Length <= 0 || file.Length > maximumBytes) throw new UseCaseException(ErrorKind.TooLarge,"حجم فایل خارج از محدوده مجاز است.");
        await using var source=file.OpenReadStream();
        var bytes=new byte[checked((int)file.Length)];
        await source.ReadExactlyAsync(bytes,cancellation);
        return bytes;
    }
}
