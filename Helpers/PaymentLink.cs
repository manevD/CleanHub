using CleanHub.Entities.Enums;
using CleanHub.ViewModels;
using QRCoder;

namespace CleanHub.Helpers
{
    /// <summary>
    /// Линк и QR-код за онлајн плаќање на фактура (страната „Плати сега“ на martihigiena.mk).
    /// Линкот ги пополнува полињата: ?faktura=15995&amp;godina=2026&amp;iznos=964&amp;ime=...&amp;adresa=...&amp;email=...
    /// Уплатата од cPay потоа сама се препознава во „Онлајн уплати“ (Faktura: 15995-2026).
    /// </summary>
    public static class PaymentLink
    {
        public static string? Build(string? payUrl, DocumentViewModel? document)
        {
            if (string.IsNullOrWhiteSpace(payUrl) || document?.Number == null || document.Date == null)
                return null;

            if (document.PaymentStatus == PaymentStatus.Платено)
                return null; // платена фактура – нема што да се плаќа

            var amount = (int)Math.Round(document.TotalOutput ?? 0, MidpointRounding.AwayFromZero);
            if (amount <= 0)
                return null;

            var query = new List<string>
            {
                "faktura=" + document.Number.Value,
                "godina=" + document.Date.Value.Year,
                "iznos=" + amount
            };

            // Име и презиме (CustomerInfo) и адреса (Adress; ако ја нема – името на зградата)
            var name = document.Customer?.CustomerInfo;
            if (!string.IsNullOrWhiteSpace(name))
                query.Add("ime=" + Uri.EscapeDataString(name.Trim()));

            var address = document.Customer?.Adress;
            if (string.IsNullOrWhiteSpace(address))
                address = document.Customer?.Building?.Name;
            if (!string.IsNullOrWhiteSpace(address))
                query.Add("adresa=" + Uri.EscapeDataString(address.Trim()));

            var email = document.Customer?.Email;
            if (!string.IsNullOrWhiteSpace(email))
                query.Add("email=" + Uri.EscapeDataString(email.Trim()));

            var separator = payUrl.Contains('?') ? "&" : "?";
            return payUrl.TrimEnd() + separator + string.Join("&", query);
        }

        /// <summary>QR-код (PNG) како data: URI – за &lt;img src&gt; во фактурата (работи и во PDF).</summary>
        public static string? QrDataUri(string? link, int pixelsPerModule = 6)
        {
            if (string.IsNullOrWhiteSpace(link))
                return null;

            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);
            return "data:image/png;base64," + Convert.ToBase64String(png);
        }
    }
}
