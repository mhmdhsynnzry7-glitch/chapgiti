using System.Text.Json.Nodes;
using ChapGiti.Api.Contracts;
using ChapGiti.Api.Http;
using ChapGiti.Application.Features;
using Microsoft.AspNetCore.Mvc;

namespace ChapGiti.Api.Controllers;

[Route("api")]
public sealed class OrdersController(OrderService orders, OrderSubmissionPolicy requirements) : ApiControllerBase
{
    [HttpGet("orders/file-policies")]
    public async Task<IResult> FilePolicies()
    {
        await orders.AuthorizeIntake();
        return Results.Json(await requirements.All());
    }

    [HttpPost("quote")]
    public async Task<IResult> Quote(QuoteRequest body) => Respond(await orders.Quote(body.ToBody()));
    [HttpPost("orders")]
    [Consumes("application/json")]
    public async Task<IResult> Create(JsonObject body) => Respond(await orders.Create(body));
    [HttpPost("orders")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ChapGiti.Domain.Printing.PrivateDocumentFormat.MultipartLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ChapGiti.Domain.Printing.PrivateDocumentFormat.MultipartLimit)]
    public async Task<IResult> CreateWithFiles()
    {
        await orders.AuthorizeIntake();
        var form = await Request.ReadFormAsync(Request.HttpContext.RequestAborted);
        if(form.Count!=1 || !form.ContainsKey("payload") || form["payload"].Count!=1 || form.Files.Any(f => f.Name is not ("file" or "files")))
            throw new ChapGiti.Application.Common.UseCaseException(ChapGiti.Application.Common.ErrorKind.Invalid,"اطلاعات سفارش و فایل‌های خدمت را ارسال کنید.");
        var payload = JsonNode.Parse(form["payload"].ToString()) as JsonObject
            ?? throw new ChapGiti.Application.Common.UseCaseException(ChapGiti.Application.Common.ErrorKind.Invalid,"اطلاعات سفارش معتبر نیست.");
        return Respond(await orders.Create(payload,form.Files.Select(f => (ChapGiti.Application.Abstractions.IUploadContent)new FormUploadContent(f, Request.HttpContext.RequestAborted)).ToList()));
    }
    [HttpPatch("customer/orders/{id:guid}/request")]
    public async Task<IResult> Edit(string id, JsonObject body) => Respond(await orders.EditRequest(id, body, false));
    [HttpPost("track")]
    public async Task<IResult> Track(JsonObject body) => Respond(await orders.Track(body));
    [HttpPost("orders/{id:guid}/files")]
    [RequestSizeLimit(ChapGiti.Domain.Printing.PrivateDocumentFormat.MultipartLimit)]
    public async Task<IResult> Upload(string id,[FromQuery] string? revisionId=null,[FromQuery] Guid? requestId=null) => Respond(await orders.Upload(id, new HttpUploadContent(Request),revisionId,requestId));
}
