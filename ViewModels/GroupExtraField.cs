namespace CleanHub.ViewModels
{
    /// <summary>
    /// Ново поле од модалот за збирна (копче „+“) – важи САМО за фактурата што се креира,
    /// не се зачувува кај зградата (BuildingProducts).
    /// </summary>
    public class GroupExtraField
    {
        public string? Notes { get; set; }
        public string? Tax { get; set; }
        /// <summary>Цена без ДДВ</summary>
        public string? Price { get; set; }
        /// <summary>Вк.распл. (со ДДВ, се дели на станарите)</summary>
        public string? Total { get; set; }
    }
}
