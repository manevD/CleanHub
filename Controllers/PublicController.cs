using System.Net;
using System.Net.Mail;
using System.Text;
using CleanHub.Config;
using CleanHub.Services.Public;
using CleanHub.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CleanHub.Controllers
{
    /// <summary>
    /// Јавен сајт на Марти Хигиена – без најава и без линк за најава.
    /// Вработените се најавуваат на /Identity/Account/Login.
    /// </summary>
    [AllowAnonymous]
    public class PublicController : Controller
    {
        private readonly IOptions<OnlinePaymentsConfig> _payments;
        private readonly IOptions<SMTPConfig> _smtp;
        private readonly ILogger<PublicController> _logger;

        public PublicController(IOptions<OnlinePaymentsConfig> payments, IOptions<SMTPConfig> smtp, ILogger<PublicController> logger)
        {
            _payments = payments;
            _smtp = smtp;
            _logger = logger;
        }

        public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
        {
            ViewBag.PayUrl = string.IsNullOrWhiteSpace(_payments.Value.PayUrl)
                ? "https://martihigiena.mk/fastpay/"
                : _payments.Value.PayUrl;
            base.OnActionExecuting(context);
        }

        [Route("")]
        [Route("Public")]
        public IActionResult Index() => View();

        [Route("uslugi")]
        public IActionResult Services() => View();

        [Route("uslugi/{slug}")]
        public IActionResult Service(string slug)
        {
            var service = ServiceCatalog.Find(slug);
            if (service == null)
                return RedirectToAction(nameof(Services));

            return View(service);
        }

        [Route("cesto-postavuvani-prasanja")]
        public IActionResult Faq() => View();

        [HttpGet]
        [Route("pobaraj-ponuda")]
        public IActionResult Quote(string? usluga)
        {
            var model = new QuoteRequestViewModel { FormTicks = DateTime.UtcNow.Ticks };
            if (ServiceCatalog.Find(usluga) is { } preselected)
                model.Services.Add(preselected.Slug);

            return View(model);
        }

        [HttpPost]
        [Route("pobaraj-ponuda")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Quote(QuoteRequestViewModel model)
        {
            // Спам: скриено поле пополнето или формата пратена за под 3 секунди
            var seconds = (DateTime.UtcNow - new DateTime(Math.Max(model.FormTicks, 0), DateTimeKind.Utc)).TotalSeconds;
            if (!string.IsNullOrEmpty(model.Website) || seconds < 3)
            {
                TempData["QuoteSent"] = true; // на ботот не му кажуваме дека е фатен
                return RedirectToAction(nameof(Quote));
            }

            if (model.HasBusiness == true && (model.BusinessArea ?? 0) <= 0)
                ModelState.AddModelError(nameof(model.BusinessArea), "Внесете ја површината на деловниот простор.");

            model.Services = model.Services.Where(s => ServiceCatalog.Find(s) != null).Distinct().ToList();

            if (!ModelState.IsValid)
            {
                model.FormTicks = DateTime.UtcNow.Ticks - TimeSpan.FromSeconds(10).Ticks;
                return View(model);
            }

            try
            {
                await SendQuoteMailAsync(model);
                TempData["QuoteSent"] = true;
                return RedirectToAction(nameof(Quote));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Побарај понуда: е-поштата не е пратена ({Address})", model.Address);
                ModelState.AddModelError(string.Empty,
                    "Барањето не е пратено поради технички проблем. Обидете се повторно или јавете се на 078 314 801.");
                model.FormTicks = DateTime.UtcNow.Ticks - TimeSpan.FromSeconds(10).Ticks;
                return View(model);
            }
        }

        private async Task SendQuoteMailAsync(QuoteRequestViewModel m)
        {
            var smtp = _smtp.Value;
            var to = string.IsNullOrWhiteSpace(smtp.Recipient) ? smtp.Email : smtp.Recipient;

            string YesNo(bool? v) => v == true ? "Да" : v == false ? "Не" : "–";
            string Num(decimal? v, string unit) => v.HasValue ? $"{v.Value:0.##} {unit}" : "–";

            var services = m.Services.Any()
                ? string.Join(", ", m.Services.Select(s => ServiceCatalog.Find(s)!.Title))
                : "–";

            var body = new StringBuilder()
                .AppendLine("Ново барање за понуда од martihigiena.mk")
                .AppendLine()
                .AppendLine($"Адреса на зградата: {m.Address}")
                .AppendLine($"Телефон: {m.Phone}")
                .AppendLine($"Е-пошта: {(string.IsNullOrWhiteSpace(m.Email) ? "–" : m.Email)}")
                .AppendLine()
                .AppendLine($"Број на катови: {m.Floors}")
                .AppendLine($"Број на станови: {m.Apartments}")
                .AppendLine($"Старост на зградата: {m.BuildingAge} год.")
                .AppendLine($"Површина на заедничките делови: {Num(m.CommonArea, "м²")}")
                .AppendLine($"Лифт: {YesNo(m.HasElevator)}")
                .AppendLine($"Деловни простории: {YesNo(m.HasBusiness)}")
                .AppendLine($"Површина на деловниот простор: {Num(m.BusinessArea, "м²")}")
                .AppendLine()
                .AppendLine($"Месечен трошок за хигиена: {Num(m.CostHygiene, "ден.")}")
                .AppendLine($"Месечен трошок за струја: {Num(m.CostElectricity, "ден.")}")
                .AppendLine($"Месечен трошок за лифт: {Num(m.CostElevator, "ден.")}")
                .AppendLine()
                .AppendLine($"Услуги: {services}")
                .AppendLine()
                .AppendLine("Забелешки:")
                .AppendLine(string.IsNullOrWhiteSpace(m.Notes) ? "–" : m.Notes)
                .ToString();

            using var client = new SmtpClient(smtp.Server);
            if (smtp.Port > 0) client.Port = smtp.Port;
            client.Credentials = new NetworkCredential(smtp.Email, smtp.Passwort);
            client.EnableSsl = true;

            using var message = new MailMessage
            {
                From = new MailAddress(smtp.Email, "martihigiena.mk"),
                Subject = $"Барање за понуда: {m.Address}",
                Body = body
            };
            message.To.Add(to);
            if (!string.IsNullOrWhiteSpace(m.Email))
                message.ReplyToList.Add(new MailAddress(m.Email));

            await client.SendMailAsync(message);
        }
    }
}
