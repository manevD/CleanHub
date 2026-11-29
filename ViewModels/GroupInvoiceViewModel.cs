namespace CleanHub.ViewModels
{
    /// <summary>Еден ред од модалот за збирна фактура по група.</summary>
    public class GroupInvoiceItem
    {
        public int BuildingId { get; set; }
        public bool Selected { get; set; }
        /// <summary>Сума за струја -> „Вк.распл.“ кај „потрошена електрична енергија“.</summary>
        public string? Electricity { get; set; }
    }

    /// <summary>Резултат по зграда (се прикажува по креирањето).</summary>
    public class GroupInvoiceResult
    {
        public int BuildingId { get; set; }
        public string BuildingName { get; set; } = "";
        /// <summary>Креираните фактури (за PDF по зграда).</summary>
        public List<int> DocumentIds { get; set; } = new();
        public int Created { get; set; }
        public float? Electricity { get; set; }
        public bool Sent { get; set; }
        public string Status { get; set; } = "";
        public bool IsError { get; set; }
    }

    public class GroupInvoiceResultViewModel
    {
        public int Group { get; set; }
        public DateOnly Date { get; set; }
        public bool Send { get; set; }
        public List<GroupInvoiceResult> Results { get; set; } = new();
    }
}
