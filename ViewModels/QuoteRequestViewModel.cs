using System.ComponentModel.DataAnnotations;

namespace CleanHub.ViewModels
{
    /// <summary>
    /// „Побарај понуда“ – полињата се исти како на martihigiena.mk/ponuda.
    /// </summary>
    public class QuoteRequestViewModel
    {
        [Required(ErrorMessage = "Внесете ја адресата на зградата.")]
        [StringLength(200)]
        [Display(Name = "Адреса на зградата")]
        public string? Address { get; set; }

        [Required(ErrorMessage = "Внесете телефон за контакт.")]
        [StringLength(40)]
        [Display(Name = "Контакт телефон")]
        public string? Phone { get; set; }

        [EmailAddress(ErrorMessage = "Внесете важечка е-пошта.")]
        [StringLength(120)]
        [Display(Name = "Е-пошта за контакт")]
        public string? Email { get; set; }

        [Required(ErrorMessage = "Внесете го бројот на катови.")]
        [Range(1, 60, ErrorMessage = "Бројот на катови е од 1 до 60.")]
        [Display(Name = "Број на катови")]
        public int? Floors { get; set; }

        [Required(ErrorMessage = "Внесете го бројот на станови.")]
        [Range(1, 1000, ErrorMessage = "Бројот на станови е од 1 до 1000.")]
        [Display(Name = "Број на станови")]
        public int? Apartments { get; set; }

        [Required(ErrorMessage = "Внесете ја староста на зградата.")]
        [Range(0, 200, ErrorMessage = "Староста е од 0 до 200 години.")]
        [Display(Name = "Старост на зградата (години)")]
        public int? BuildingAge { get; set; }

        [Required(ErrorMessage = "Внесете ја површината на заедничките делови.")]
        [Range(1, 100000, ErrorMessage = "Внесете површина во м².")]
        [Display(Name = "Површина на заедничките делови (м²)")]
        public decimal? CommonArea { get; set; }

        [Required(ErrorMessage = "Одберете дали има лифт.")]
        [Display(Name = "Лифт")]
        public bool? HasElevator { get; set; }

        [Required(ErrorMessage = "Одберете дали има деловни простории.")]
        [Display(Name = "Деловни простории во зградата")]
        public bool? HasBusiness { get; set; }

        [Range(0, 100000, ErrorMessage = "Внесете површина во м².")]
        [Display(Name = "Површина на деловниот простор (м²)")]
        public decimal? BusinessArea { get; set; }

        [Range(0, 10000000)]
        [Display(Name = "Сегашен месечен трошок за хигиена (ден.)")]
        public decimal? CostHygiene { get; set; }

        [Range(0, 10000000)]
        [Display(Name = "Сегашен месечен трошок за струја (ден.)")]
        public decimal? CostElectricity { get; set; }

        [Range(0, 10000000)]
        [Display(Name = "Сегашен месечен трошок за лифт (ден.)")]
        public decimal? CostElevator { get; set; }

        /// <summary>Услуги што ги бара (slug-ови од ServiceCatalog).</summary>
        public List<string> Services { get; set; } = new();

        [StringLength(2000)]
        [Display(Name = "Дополнителни забелешки")]
        public string? Notes { get; set; }

        /// <summary>Замка за спам-ботови – луѓето не го гледаат ова поле.</summary>
        public string? Website { get; set; }

        /// <summary>Време на отворање на формата (ботовите праќаат за под 3 секунди).</summary>
        public long FormTicks { get; set; }
    }
}
