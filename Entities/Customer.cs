using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CleanHub.Entities;

public partial class Customer
{
    public int Id { get; set; }

    public string CustomerInfo { get; set; }

    public int ApartmentUnit { get; set; }
    public string? Adress { get; set; }

    public string? PhoneNumber { get; set; }
    public int OrderNumber { get; set; }
    [EmailAddress]
    public string? Email { get; set; }
    public string? PartnerOpis { get; set; }
    public bool Hide { get; set; }
    public string? Web { get; set; }

    public bool? Inactive { get; set; }
    public bool Garage { get; set; }
    /// <summary>Фактура секој месец (Креирај збирна за фирми – се прикажува директно)</summary>
    public bool EveryMonth { get; set; }
    public DateOnly? InactiveDatum { get; set; }
    public DateOnly? ActiveDatum { get; set; }
    public DateOnly? SubscriptionDate { get; set; }

    [ForeignKey(nameof(Building))]
    public int? BuildingId { get; set; }
    public Building? Building { get; set; }
    [ForeignKey(nameof(Activity))]
    public int? ActivityId { get; set; }
    public Activity? Activity { get; set; }
    public bool? PhysicalPerson { get; set; }
    public int? Subscription { get; set; }
    public List<BookFinancial>? BookFinancials { get; set; } = null!;
    public List<Document>? Documents { get; set; }
    public bool SetCost { get; set; }
    public string? SubscriptionDescription { get; set; }

    public bool PresmetajAdministrativniTrosoci { get; set; } = true;

    public bool PresmetajKomunalnaTaksaJavnoOsvetluvanje { get; set; } = true;

    public bool PresmetajOdrzuvanjeLift { get; set; } = true;

    public bool PresmetajOdrzuvanjeSmetki { get; set; } = true;

    public bool PresmetajPotrosenaElektricnaEnergija { get; set; } = true;

    public bool PresmetajRezervenFond { get; set; } = true;

    public bool PresmetajUpravitel { get; set; } = true;

    public bool PresmetajCistenjeVlez { get; set; } = true;

}