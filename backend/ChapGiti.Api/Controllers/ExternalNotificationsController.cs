using ChapGiti.Api.Http;
using ChapGiti.Application.Features;
using ChapGiti.Application.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace ChapGiti.Api.Controllers;

public sealed record DeviceEnrollment(Guid SubscriberId);
public sealed record DeviceConfirmation(string Proof);
public sealed record AdminChannelTest(string? Channel, Guid? DeviceId, Guid? RequestId, Guid? OrderId);

[Route("api/customer/notifications/devices")]
public sealed class CustomerDevicesController(ExternalNotificationService delivery) : ApiControllerBase
{
    [HttpGet] public async Task<IResult> List() => Respond(await delivery.Devices(false));
    [HttpPost] public async Task<IResult> Enroll(DeviceEnrollment body) => Respond(await delivery.Enroll(false, body.SubscriberId));
    [HttpPost("{id:guid}/confirm")] public async Task<IResult> Confirm(Guid id, DeviceConfirmation body) => Respond(await delivery.Confirm(false, id, body.Proof));
    [HttpDelete("{id:guid}")] public async Task<IResult> Revoke(Guid id) => Respond(await delivery.Revoke(false, id));
}

[RequireAdministrator]
[Route("api/admin/notifications")]
public sealed class AdminDeliveryController(ExternalNotificationService delivery) : ApiControllerBase
{
    [HttpGet("devices")] public async Task<IResult> List() => Respond(await delivery.Devices(true));
    [HttpPost("devices")] public async Task<IResult> Enroll(DeviceEnrollment body) => Respond(await delivery.Enroll(true, body.SubscriberId));
    [HttpPost("devices/{id:guid}/confirm")] public async Task<IResult> Confirm(Guid id, DeviceConfirmation body) => Respond(await delivery.Confirm(true, id, body.Proof));
    [HttpDelete("devices/{id:guid}")] public async Task<IResult> Revoke(Guid id) => Respond(await delivery.Revoke(true, id));
    [HttpPost("devices/{id:guid}/approve")] public async Task<IResult> Approve(Guid id) => Respond(await delivery.Approve(id));
    [HttpGet("settings")] public async Task<IResult> Settings() => Respond(await delivery.Settings());
    [HttpPut("settings")] public async Task<IResult> Save(DeliveryPolicy policy) => Respond(await delivery.Save(policy));
    [HttpPost("test")] public async Task<IResult> Test(AdminChannelTest body) => Respond(await delivery.Test(body.Channel, body.DeviceId, body.RequestId, body.OrderId));
    [HttpGet("test-orders")] public async Task<IResult> TestOrders() => Respond(await delivery.TestOrders());
    [HttpGet("test/{id:long}")] public async Task<IResult> TestStatus(long id) => Respond(await delivery.TestStatus(id));
}
