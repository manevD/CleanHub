namespace CleanHub.ViewModels
{
    /// <summary>
    /// Ред (ставка) за „Креирај збирна за фирми“ – од последната фактура на фирмата,
    /// може да се смени/додаде во модалот; важи само за фактурата што се креира.
    /// </summary>
    public class FirmInvoiceRow
    {
        public string? Notes { get; set; }
        public string? Unit { get; set; }
        public string? Quantity { get; set; }
        public string? Tax { get; set; }
        /// <summary>Цена без ДДВ</summary>
        public string? Price { get; set; }
    }
}
