import { NotificationList } from "@/components/notification-center";
import { requireCustomerProfile } from "@/lib/customer";

export const metadata = { title: "اعلان‌های من", robots: { index: false, follow: false } };

export default async function Page() {
  await requireCustomerProfile("/account/notifications");
  return <section className="container page-body"><div className="panel">
    <h1>اعلان‌های من</h1><NotificationList />
  </div></section>;
}
