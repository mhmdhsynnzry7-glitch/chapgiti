namespace ChapGiti.Application.Notifications;

// Names also identify the operator-configured Body IDs.
public enum OrderSmsTemplate
{
    ORDER_CREATED, QUOTE_ISSUED, CORRECTION_REQUESTED, TERMS_ISSUED, CUSTOMER_ACTION, ORDER_READY, ORDER_REJECTED
}

public sealed record OrderSms(OrderSmsTemplate Template, string TrackingCode);

public static class OrderSmsTemplates
{
    private static readonly Dictionary<string, (OrderSmsTemplate Template, string Recipient)> ByEvent = new(StringComparer.Ordinal)
    {
        ["order.created"] = (OrderSmsTemplate.ORDER_CREATED, "admin"),
        ["quote.issued"] = (OrderSmsTemplate.QUOTE_ISSUED, "customer"),
        ["order.information_requested"] = (OrderSmsTemplate.CORRECTION_REQUESTED, "customer"),
        ["order.correction_requested"] = (OrderSmsTemplate.CORRECTION_REQUESTED, "customer"),
        ["order.terms_issued"] = (OrderSmsTemplate.TERMS_ISSUED, "customer"),
        ["order.correction_submitted"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["order.information_provided"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["order.request_edited"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["quote.accepted"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["quote.revision_requested"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["quote.declined"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["order.terms_accepted"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["order.terms_amendment"] = (OrderSmsTemplate.CUSTOMER_ACTION, "admin"),
        ["order.ready"] = (OrderSmsTemplate.ORDER_READY, "customer"),
        ["order.rejected"] = (OrderSmsTemplate.ORDER_REJECTED, "customer")
    };

    public static IReadOnlyCollection<string> Events => ByEvent.Keys;

    public static OrderSmsTemplate? For(string eventType, string recipient) =>
        ByEvent.TryGetValue(eventType, out var route) && route.Recipient == recipient ? route.Template : null;
}
