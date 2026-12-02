using CleanHub.Config;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CleanHub.Controllers
{
    /// <summary>
    /// Јавна почетна страна на Марти Хигиена („/“) – без најава и без линк за најава.
    /// Вработените се најавуваат на /Identity/Account/Login.
    /// </summary>
    [AllowAnonymous]
    public class PublicController : Controller
    {
        private readonly IOptions<OnlinePaymentsConfig> _payments;

        public PublicController(IOptions<OnlinePaymentsConfig> payments)
        {
            _payments = payments;
        }

        [Route("")]
        [Route("Public")]
        public IActionResult Index()
        {
            ViewBag.PayUrl = string.IsNullOrWhiteSpace(_payments.Value.PayUrl)
                ? "https://martihigiena.mk/fastpay/"
                : _payments.Value.PayUrl;

            return View();
        }
    }
}
