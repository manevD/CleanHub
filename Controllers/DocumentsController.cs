using CleanHub.Attribute;
using CleanHub.Config;
using CleanHub.Entities;
using CleanHub.Entities.Enums;
using CleanHub.Extensions;
using CleanHub.Helpers;
using CleanHub.Infrastructure.Data;
using CleanHub.Services;
using CleanHub.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SelectPdf;
using System.Data;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using PaymentStatus = CleanHub.Entities.Enums.PaymentStatus;
using SpecialInvoice = CleanHub.Entities.SpecialInvoice;

namespace CleanHub.Controllers
{
    [RequireLogin]
    public class DocumentsController(IOptions<CompanyConfig> _config, IUnitOfWork _unitOfWork, ICompositeViewEngine _viewEngine, IOptions<SMTPConfig> _smtpConfig, IHttpContextAccessor _httpContextAccessor, ApplicationDbMartiContext _context) : Controller
    {
        public List<Building> Buildings { get; set; } = _unitOfWork.Buildings.GetAll().ToList();

        private async Task<string> RenderPartialViewToStringAsync(string viewPath, object model)
        {
            ViewData.Model = model;
            using (var writer = new StringWriter())
            {
                var viewResult = _viewEngine.GetView("", viewPath, false);

                if (viewResult.View == null)
                {
                    throw new ArgumentNullException($"The view '{viewPath}' was not found.");
                }

                var viewContext = new ViewContext(
                    ControllerContext,
                    viewResult.View,
                    ViewData,
                    TempData,
                    writer,
                    new HtmlHelperOptions()
                );

                await viewResult.View.RenderAsync(viewContext);
                return writer.GetStringBuilder().ToString();
            }
        }

        private async void SendNotificationMail(Customer customer, string description)
        {
            using (SmtpClient smtpClient = new SmtpClient(_smtpConfig.Value.Server))
            {
                smtpClient.Credentials = new NetworkCredential(_smtpConfig.Value.Email, _smtpConfig.Value.Passwort);
                smtpClient.EnableSsl = true;
                string emailBody =
                    @$"Почитувани,
                            Сакаме да ве известиме дека за сметката {description} немате доволно средства да се покрие од вашата претплата.
                            Во случај на било какви прашања или недоразбирања можете слободно да не контактирате. Ви благодариме за Вашето внимание и соработка.
                            Со почит,
                            {_config.Value.Name}
                            {_config.Value.PhoneNumber}
                            {_config.Value.Email}
                            {_config.Value.Address}";
                MailMessage message = new MailMessage();
                message.From = new MailAddress(_smtpConfig.Value.Email);
                message.To.Add(customer.Email);
                message.Subject = "Известување Марти Хигиена";
                message.Body = emailBody;
                smtpClient.UseDefaultCredentials = false;
                await smtpClient.SendMailAsync(message);
            }
        }

        [HttpPost]
        public async Task<IActionResult> Pay(int invoiceId, PaymentType PaymentType, DateTime PaymentDate, string PaymentNumber, string PaymentDescription)
        {
            var document = await _unitOfWork.Documents.Query()
                .FirstOrDefaultAsync(x => x.Id == invoiceId);

            if (document == null)
            {
                return BadRequest("Сметката не е пронајдена.");
            }

            document.PaymentStatus = PaymentStatus.Платено;
            document.PaymentDate = DateOnly.FromDateTime(PaymentDate);
            document.PaymentDescription = PaymentDescription;
            document.PaymentType = PaymentType;
            document.PaymentNumber = PaymentNumber;

            var viewModel = App.FullMapper.Map<DocumentViewModel>(document);
            SetStatusPayment(viewModel);

            await _unitOfWork.SaveChangesAsync();

            return Ok(new { success = true });
        }

        /// <summary>Брзо плаќање: неплатените фактури на партнер (сè освен „Платено“).</summary>
        [HttpGet]
        public async Task<IActionResult> GetUnpaidInvoices(int customerId)
        {
            return Json(await InvoiceSearchResultsAsync(
                _unitOfWork.Documents.Query().Where(x => x.CustomerId == customerId && x.PaymentStatus != PaymentStatus.Платено),
                50));
        }

        /// <summary>
        /// Брзо плаќање: пребарување фактура директно по број (Number).
        /// unpaidOnly = true (Брзо плаќање): само неплатените; Онлајн уплати ги бара сите.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> FindInvoiceByNumber(int number, bool unpaidOnly = false)
        {
            var query = _unitOfWork.Documents.Query().Where(x => x.Number == number);

            if (unpaidOnly)
                query = query.Where(x => x.PaymentStatus != PaymentStatus.Платено);

            return Json(await InvoiceSearchResultsAsync(query, 10));
        }

        private async Task<IEnumerable<object>> InvoiceSearchResultsAsync(IQueryable<Document> query, int take)
        {
            var docs = await query
                .AsNoTracking()
                .OrderByDescending(x => x.Date)
                .ThenByDescending(x => x.Id)
                .Take(take)
                .Select(x => new
                {
                    x.Id,
                    x.Number,
                    x.CustomerId,
                    Customer = x.Customer != null ? x.Customer.CustomerInfo : null,
                    Building = x.Customer != null && x.Customer.Building != null ? x.Customer.Building.Name : null,
                    x.ToDocument,
                    x.Date,
                    x.TotalOutput,
                    x.PaymentStatus,
                    x.PaymentDate,
                    x.PaymentNumber
                })
                .ToListAsync();

            var mk = new System.Globalization.CultureInfo("mk-MK");
            return docs.Select(d => (object)new
            {
                id = d.Id,
                number = d.Number,
                customerId = d.CustomerId,
                customer = d.Customer,
                building = d.Building,
                period = d.ToDocument,
                date = d.Date?.ToString("dd.MM.yyyy"),
                month = d.Date?.Month,
                year = d.Date?.Year,
                total = ((double)(d.TotalOutput ?? 0)).ToString("N2", mk) + " МКД",
                status = d.PaymentStatus.ToString(),
                paid = d.PaymentStatus == PaymentStatus.Платено,
                paymentDate = d.PaymentDate?.ToString("dd.MM.yyyy"),
                paymentNumber = d.PaymentNumber
            }).ToList();
        }

        public async Task CreateAndSend(DocumentViewModel document)
        {
            using (SmtpClient smtpClient = new SmtpClient(_smtpConfig.Value.Server))
            {
                smtpClient.Credentials = new NetworkCredential(_smtpConfig.Value.Email, _smtpConfig.Value.Passwort);
                smtpClient.EnableSsl = true;
                if (document.CustomerId == null)
                {
                    var documentEntity = await _unitOfWork.Documents.GetByIdAsync(d => d.Id == document.Id, query => query.Include(d => d.Books).Include(d => d.Customer));
                    if (documentEntity != null)
                    {
                        document = App.FullMapper.Map<DocumentViewModel>(documentEntity);
                    }
                }

                document.IsForPdf = true;

                string htmlContent =
                    await RenderPartialViewToStringAsync("~/Views/Shared/_DocumentDetailPartial.cshtml", document);
                var request = _httpContextAccessor?.HttpContext?.Request;
                string baseUrl = $"{request?.Scheme}://{request?.Host.Value}/";
                HtmlToPdf converter = new HtmlToPdf();
                htmlContent = PdfSpeed.Prepare(converter, htmlContent);
                PdfDocument doc = converter.ConvertHtmlString(htmlContent, baseUrl);
                MemoryStream pdfStream = new MemoryStream();

                doc.Save(pdfStream);
                pdfStream.Position = 0;
                string emailBody = string.Empty;
                if (document.PaymentStatus == (int)PaymentStatus.Платено)
                {
                    emailBody =
                    @$"Почитувани,

                            Во прилог ви ја праќаме сметката за {document.Date.Value.Month}/{document.Date.Value.Year}. 
                            Во случај на било какви прашања или недоразбирања можете слободно да не контактирате. Ви благодариме за Вашето внимание и соработка.
                            Со почит,
                            {_config.Value.Name}
                            {_config.Value.PhoneNumber}
                            {_config.Value.Email}
                            {_config.Value.Address}";
                }
                else
                {
                    emailBody =
                    @$"Почитувани,

                            Во прилог ви ја праќаме сметката за {document.Date.Value.Month}/{document.Date.Value.Year}. Ве молиме, проверете ја прикачената сметка и извршете ги потребните активности за плаќање.
                            Во случај на било какви прашања или недоразбирања можете слободно да не контактирате. Ви благодариме за Вашето внимание и соработка.
                            Со почит,
                            {_config.Value.Name}
                            {_config.Value.PhoneNumber}
                            {_config.Value.Email}
                            {_config.Value.Address}";
                }

                MailMessage message = new MailMessage();
                message.From = new MailAddress(_smtpConfig.Value.Email);
                message.To.Add(document?.Customer?.Email);
                message.Subject = string.Concat("Сметка Марти Хигиена ", document.Customer?.CustomerInfo, " за ", document.Date.Value.Month, "/",
                    document.Date.Value.Year);
                message.Body = emailBody;
                message.Attachments.Add(new Attachment(pdfStream,
                    string.Concat("МартиХигиена", document.Date.Value.Month, "/", document.Date.Value.Year, ".pdf")));
                smtpClient.UseDefaultCredentials = false;
                await smtpClient.SendMailAsync(message);
                doc.Close();
            }
        }

        private int GetOverdueFeePercentage(int overdueDays)
        {
            if (overdueDays == 0) return 0;
            if (overdueDays < 30) return 2;
            else if (overdueDays >= 31 && overdueDays <= 60) return 4;
            else if (overdueDays >= 61 && overdueDays <= 90) return 6;
            else if (overdueDays >= 91 && overdueDays <= 180) return 8;
            else if (overdueDays >= 181 && overdueDays <= 360) return 10;
            else if (overdueDays >= 361 && overdueDays <= 730) return 13;
            else return 16;
        }

        [Route("Сметки")]
        public IActionResult Index(bool? fromPaymentStatus)
        {
            if (!fromPaymentStatus.HasValue || !fromPaymentStatus.Value)
            {
                ViewBag.PaymentStatusList = Enum.GetValues(typeof(PaymentStatus))
                    .Cast<PaymentStatus>()
                    .Select(e => new SelectListItem
                    {
                        Text = e.GetEnumDescription(),
                        Value = ((int)e).ToString()
                    })
                    .ToList();

                if (!Buildings.Any())
                {
                    throw new Exception("No buildings found in the database.");
                }

                Buildings.Insert(0, new Building { Name = "Сите", Id = 0 });
                ViewBag.Buildings = new SelectList(Buildings, "Id", "Name");
            }
            else
            {
                var selectedId = TempData["SelectedBuildingId"] as int?;
                var selectedName = TempData["SelectedBuildingName"] as string;

                ViewBag.Buildings = new SelectList(Buildings, "Id", "Name", selectedId);
                ViewBag.SelectedBuildingName = selectedName;
                ViewBag.BuildingId = selectedId;

                ViewBag.PaymentStatusList = Enum.GetValues(typeof(PaymentStatus))
              .Cast<PaymentStatus>()
              .Select(e => new SelectListItem
              {
                  Text = e.GetEnumDescription(),
                  Value = ((int)e).ToString(),
                  Selected = (int)e == (int)Entities.Enums.PaymentStatus.Неплатено
              })
              .ToList();
            }
            return View("Index");
        }

        [HttpGet]
        public async Task<IActionResult> InvoiceFiltered(int? buildingId, int? paymentStatusId, int? year)
        {
            Buildings.Insert(0, new Building() { Name = "Сите", Id = 0 });

            if (!buildingId.HasValue)
            {
                return RedirectToAction(nameof(Index));
            }

            if (!Buildings.Any())
            {
                throw new Exception("No buildings found in the database.");
            }

            ViewBag.PaymentStatusList = Enum.GetValues(typeof(PaymentStatus))
                .Cast<PaymentStatus>()
                .Select(e => new SelectListItem
                {
                    Text = e.GetEnumDescription(),
                    Value = ((int)e).ToString(),
                    Selected = (int)e == paymentStatusId
                })
                .ToList();

            var building = await _unitOfWork.Buildings.GetByIdAsync(x => x.Id == buildingId.Value, inc => inc.Include(c => c.Customers));
            if (building != null)
            {
                ViewBag.Buildings = new SelectList(Buildings, "Id", "Name", building.Id);
                ViewBag.SelectedBuildingName = building.Name;
                ViewBag.BuildingId = building.Id;
                ViewBag.Customers = building.Customers.ToList();

                var bookFinancials = _unitOfWork.BookFinancials
                    .GetAllNoTrakcing(query => query
                        .Include(bf => bf.Customer)
                        .Where(bf =>
                            bf.Customer.BuildingId == buildingId.Value &&
                            (bf.InvoiceId == (int)InvoiceTyp.Recieve || bf.DocumentTypId == 11) &&
                            bf.InvoiceId != 1201
                        )
                    )
                    .ToList();

                var dataDocument = _unitOfWork.Documents.GetAllNoTrakcing(query => query
                            .Include(bf => bf.Customer)
                            .Where(bf => bf.Customer.BuildingId == buildingId.Value)).ToList();
                ViewBag.Documents = dataDocument;
                ViewBag.BookFinancials = bookFinancials;

                var customerBalances = building.Customers.Select(c =>
                {
                    var customerDocs = dataDocument.Where(x => x.CustomerId == c.Id).ToList();
                    var dataBookFinancial = bookFinancials.Where(x => x.CustomerId == c.Id).ToList();

                    var pobaruva = dataBookFinancial.Sum(x => x.Demands);

                    double dolzi = customerDocs
                        .Where(x => x.Date.HasValue && x.Date.Value > new DateOnly(2021, 1, 1))
                        .Sum(x => (double)(x.TotalOutput ?? 0));

                    if (dataBookFinancial.Any(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1)))
                    {
                        dolzi += dataBookFinancial
                            .Where(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1))
                            .Sum(x => x.Owes);
                    }

                    var saldo = pobaruva - dolzi;

                    return new
                    {
                        Customer = c,
                        Pobaruva = pobaruva,
                        Dolzi = dolzi,
                        Saldo = saldo
                    };

                }).ToList();

                ViewBag.CustomerBalances = customerBalances;
            }

            int selectedYear = year ?? DateTime.Now.Year;
            ViewBag.Year = selectedYear;

            var documentEntities = await GetDocumentsByYear(buildingId, paymentStatusId, selectedYear);

            var documents = App.FullMapper.Map<List<DocumentViewModel>>(documentEntities);
            if (paymentStatusId == (int)PaymentStatus.Неплатено)
            {
                ViewBag.Docs = App.FullMapper.Map<List<DocumentViewModel>>(await GetDocumentsByYear(buildingId, (int)PaymentStatus.Платено, selectedYear));
            }
            else
            {
                ViewBag.Docs = documents;
            }
            return View("Index", documents
                .OrderBy(x => x.Date.HasValue ? x.Date.Value : DateOnly.MinValue)
                .ToList());
        }

        private async Task<List<Document>> GetDocumentsByYear(int? buildingId, int? paymentStatusId, int? year)
        {
            var query = await _unitOfWork.Documents.GetAllWithIncludeAsync(
                q => q.Include(d => d.Customer)
                      .ThenInclude(c => c.Building),

                d =>
                    (buildingId.GetValueOrDefault() == 0 || d.Customer.BuildingId == buildingId.Value) &&
                    (paymentStatusId == (int)PaymentStatus.Сите || (int)d.PaymentStatus == paymentStatusId)
            );

            if (year.HasValue)
            {
                query = query
                    .Where(d => d.Date.HasValue && d.Date.Value.Year == year.Value)
                    .ToList();
            }

            return query;
        }

        private async Task<List<Document>> GetDocuments(int? buildingId, int? paymentStatusId, string dateFrom, string dateTo)
        {
            var query = await _unitOfWork.Documents.GetAllWithIncludeAsync(
                query => query.Include(d => d.Customer).ThenInclude(c => c.Building),
                d =>
                    (buildingId.GetValueOrDefault() == 0 || d.Customer.BuildingId == buildingId.Value) &&
                    (paymentStatusId == (int)PaymentStatus.Сите || (int)d.PaymentStatus == paymentStatusId)
            );

            if (!string.IsNullOrEmpty(dateFrom) && !string.IsNullOrEmpty(dateTo))
            {
                var startDate = DateOnly.ParseExact(dateFrom, "dd.MM.yyyy", null);
                var endDate = DateOnly.ParseExact(dateTo, "dd.MM.yyyy", null);
                query = query.Where(d => d.Date >= startDate && d.Date <= endDate).ToList();
            }

            return query;
        }

        public async Task<IActionResult> JustSetDocumentPayedStatus(int id, int? year, int? buildingId, int? paymentStatusId, string buildingName)
        {
            if (id == 0) return NotFound();

            var documentEntity = await _unitOfWork.Documents.GetByIdAsync(xd => xd.Id == id);
            if (documentEntity == null) return NotFound();

            documentEntity.PaymentStatus = PaymentStatus.Платено;
            _unitOfWork.Documents.Update(documentEntity);
            await _unitOfWork.SaveChangesAsync();

            return RedirectToAction("InvoiceFiltered", new
            {
                year = year,
                buildingId = buildingId,
                paymentStatusId = paymentStatusId,
                buildingName = buildingName
            });
        }

        public async Task<IActionResult> JustSetDocumentNotPayedStatus(int id, int? year, int? buildingId, int? paymentStatusId, string buildingName)
        {
            if (id == 0) return NotFound();

            var documentEntity = await _unitOfWork.Documents.GetByIdAsync(xd => xd.Id == id);
            if (documentEntity == null) return NotFound();

            documentEntity.PaymentStatus = PaymentStatus.Неплатено;
            _unitOfWork.Documents.Update(documentEntity);
            await _unitOfWork.SaveChangesAsync();

            return RedirectToAction("InvoiceFiltered", new
            {
                year = year,
                buildingId = buildingId,
                paymentStatusId = paymentStatusId,
                buildingName = buildingName
            });
        }
        public async Task<IActionResult> Details(int? id)
        {
            if (id == null) return NotFound();

            var documentEntity = await _unitOfWork.Documents.GetByIdAsync(xd => xd.Id == id, d => d.Include(x => x.Books).Include(d => d.Customer).ThenInclude(b => b.Building));
            var documentViewModel = App.FullMapper.Map<DocumentViewModel>(documentEntity);

            if (documentViewModel == null) return NotFound();

            documentViewModel.Company = App.FullMapper.Map<CompanyConfig>(_config.Value);
            if (documentViewModel.Books != null && documentViewModel.Books.Any(x => x.Hide))
            {
                var sb = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(documentViewModel.Company?.InvoiceNotice))
                    sb.AppendLine(documentViewModel.Company.InvoiceNotice);

                foreach (var book in documentViewModel.Books.Where(x => x.Hide))
                {
                    if (!string.IsNullOrWhiteSpace(book.ArticleNotes))
                        sb.AppendLine($"<b style='color: red;'> за {documentViewModel.ToDocument} трошок за {book.ArticleNotes} имате {book.Total} мкд </b><br/>");
                }
                documentViewModel.Company.InvoiceNotice = sb.ToString();

                documentViewModel.Books = documentViewModel.Books.Where(x => !x.Hide).ToList();
            }

            var utcToday = DateOnly.FromDateTime(DateTime.UtcNow);

            var customerDocs = await _unitOfWork.Documents.GetAllAsync(x => x.Where(c =>
                c.CustomerId == documentViewModel.CustomerId &&
                c.DateReceived.HasValue &&
                c.DateReceived.Value < utcToday
            ));
            var dataBookFinancial = await _unitOfWork.BookFinancials.GetAllAsync(x => x.Where(b => b.CustomerId == documentViewModel.CustomerId && b.InvoiceId == (int)InvoiceTyp.Recieve));

            var pobaruva = dataBookFinancial.Sum(x => x.Demands);

            double dolzi = customerDocs
                .Where(x => x.Date.HasValue && x.Date.Value > new DateOnly(2021, 1, 1))
                .Sum(x => (double)(x.TotalOutput ?? 0));

            if (dataBookFinancial.Any(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1)))
            {
                dolzi += dataBookFinancial
                    .Where(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1))
                    .Sum(x => x.Owes);
            }

            var saldo = pobaruva - dolzi;
            if (dolzi > pobaruva)
            {
                documentViewModel.Debt = saldo.ToString();
            }

            //var results = GetFilteredBookFinancials(1201, documentViewModel.Customer.BuildingId).ToList();
            //var demands = results.Where(x => !x.DontSum).Sum(su => su.Demands);
            //var owes = results.Where(x => !x.DontSum).Sum(su => su.Owes);
            //documentViewModel.TotalBuildingOwes = owes;
            //documentViewModel.TotalBuildingDemands = demands;

            return PartialView("_DocumentDetailPartial", documentViewModel);
        }
        public async Task<IActionResult> DetailsMemorandum(int? id)
        {
            if (id == null) return NotFound();

            var documentEntity = await _unitOfWork.Documents.GetByIdAsync(xd => xd.Id == id, d => d.Include(x => x.Books).Include(d => d.Customer).ThenInclude(b => b.Building));
            var documentViewModel = App.FullMapper.Map<DocumentViewModel>(documentEntity);

            if (documentViewModel == null) return NotFound();

            documentViewModel.Company = App.FullMapper.Map<CompanyConfig>(_config.Value);
            if (documentViewModel.Books != null && documentViewModel.Books.Any(x => x.Hide))
            {
                var sb = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(documentViewModel.Company?.InvoiceNotice))
                    sb.AppendLine(documentViewModel.Company.InvoiceNotice);

                foreach (var book in documentViewModel.Books.Where(x => x.Hide))
                {
                    if (!string.IsNullOrWhiteSpace(book.ArticleNotes))
                        sb.AppendLine($"<b style='color: red;'> за {documentViewModel.ToDocument} трошок за {book.ArticleNotes} имате {book.Total} мкд </b><br/>");
                }
                documentViewModel.Company.InvoiceNotice = sb.ToString();

                documentViewModel.Books = documentViewModel.Books.Where(x => !x.Hide).ToList();
            }

            var utcToday = DateOnly.FromDateTime(DateTime.UtcNow);

            var customerDocs = await _unitOfWork.Documents.GetAllAsync(x => x.Where(c =>
                c.CustomerId == documentViewModel.CustomerId &&
                c.DateReceived.HasValue &&
                c.DateReceived.Value < utcToday
            ));
            var dataBookFinancial = await _unitOfWork.BookFinancials.GetAllAsync(x => x.Where(b => b.CustomerId == documentViewModel.CustomerId && b.InvoiceId == (int)InvoiceTyp.Recieve));

            var pobaruva = dataBookFinancial.Sum(x => x.Demands);

            double dolzi = customerDocs
                .Where(x => x.Date.HasValue && x.Date.Value > new DateOnly(2021, 1, 1))
                .Sum(x => (double)(x.TotalOutput ?? 0));

            if (dataBookFinancial.Any(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1)))
            {
                dolzi += dataBookFinancial
                    .Where(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1))
                    .Sum(x => x.Owes);
            }

            var saldo = pobaruva - dolzi;
            if (dolzi > pobaruva)
            {
                documentViewModel.Debt = saldo.ToString();
            }

            //var results = GetFilteredBookFinancials(1201, documentViewModel.Customer.BuildingId).ToList();
            //var demands = results.Where(x => !x.DontSum).Sum(su => su.Demands);
            //var owes = results.Where(x => !x.DontSum).Sum(su => su.Owes);
            //documentViewModel.TotalBuildingOwes = owes;
            //documentViewModel.TotalBuildingDemands = demands;

            return PartialView("_DocumentDetailPartialMemorandum", documentViewModel);
        }

        [Route("креирајФактураЗаСтанар")]
        public async Task<IActionResult> CreateForCustomer(int? customerId)
        {
            var documentViewModel = new DocumentViewModel();

            // Само Id и име (порано: целата табела со следење на промени)
            var customers = _unitOfWork.Customers.Query()
                .AsNoTracking()
                .Select(x => new Customer
                {
                    Id = x.Id,
                    CustomerInfo = x.CustomerInfo
                })
                .ToList();

            var selectedCustomer = customers.FirstOrDefault(x => x.Id == customerId) ?? customers.FirstOrDefault();
            ViewBag.SelectedCustomerName = selectedCustomer?.CustomerInfo;
            documentViewModel.Company = _config.Value;

            ViewBag.Customers = new SelectList(customers, "Id", "CustomerInfo", selectedCustomer?.Id);

            if (!customerId.HasValue)
            {
                return View(documentViewModel);
            }

            var customer = _unitOfWork.Customers
                .GetAll(include: inc => inc
                    .Include(x => x.Building)
                    .ThenInclude(x => x.BuildingProducts))
                .FirstOrDefault(x => x.Id == customerId);

            if (customer == null)
            {
                return View(documentViewModel);
            }

            documentViewModel.CustomerId = customerId;

            if (customer.Building != null)
            {
                documentViewModel.Building = App.FullMapper.Map<BuildingViewModel>(customer.Building);
            }

            documentViewModel.Building ??= new BuildingViewModel();

            if (!(documentViewModel.Building.BuildingProducts?.Any() ?? false))
            {
                var products = await _unitOfWork.Products.GetAllAsync();
                documentViewModel.Building.BuildingProducts = App.FullMapper.Map<List<BuildingProductViewModel>>(products);
            }

            var reserveFund = documentViewModel.Building.ReserveFund;

            if (reserveFund != null)
            {
                foreach (var product in documentViewModel.Building.BuildingProducts.Where(p => p.ArticleNotes?.Contains("Резервен") == true))
                {
                    product.Price = reserveFund.Value;
                }
            }

            documentViewModel.BuildingId = documentViewModel.Building.Id;

            return View(documentViewModel);
        }

        [HttpPost]
        [Route("креирајФактураЗаСтанар")]
        public async Task<IActionResult> CreateForCustomer(DocumentViewModel documentViewModel, string actionType)
        {
            var (docEntity, building) = await CreateInvoiceForCustomerAsync(documentViewModel);

            HttpContext.Session.Remove("Documents");
            bool send = actionType == "send";
            return await PrintDocuments(new List<Document> { docEntity }, building, send);
        }

        /// <summary>
        /// Креира фактура за еден станар/фирма – логиката од „Поединечна за станар“ (CreateForCustomer POST).
        /// Се користи и од „Креирај збирна за фирми“.
        /// </summary>
        private async Task<(Document DocEntity, Building Building)> CreateInvoiceForCustomerAsync(DocumentViewModel documentViewModel)
        {
            var customer = await _unitOfWork.Customers.GetByIdAsync(x => x.Id == documentViewModel.CustomerId);

            documentViewModel.BuildingId = customer.BuildingId;
            var buildingProductsFromBuilding = _unitOfWork.Buildings.GetAllBuildingProducts(documentViewModel.BuildingId.Value).ToList();
            var buildingProdutsToRemove = documentViewModel.Building?.BuildingProducts.Where(x => string.IsNullOrWhiteSpace(x.ArticleNotes)).ToList();

            if (buildingProdutsToRemove != null && buildingProdutsToRemove.Any())
            {
                foreach (var buildingProduct in buildingProdutsToRemove)
                {
                    documentViewModel.Building?.BuildingProducts.Remove(buildingProduct);
                }
            }

            if (buildingProductsFromBuilding != null && buildingProductsFromBuilding.Any())
            {
                if (buildingProductsFromBuilding.Count != documentViewModel.Building?.BuildingProducts.Count)
                {
                    var existingNotes = buildingProductsFromBuilding
                        .Select(bp => bp.ArticleNotes?.Trim())
                        .Where(note => !string.IsNullOrEmpty(note))
                        .ToList();

                    var productsToAdd = documentViewModel.Building?.BuildingProducts
                        .Where(x => !string.IsNullOrWhiteSpace(x.ArticleNotes) && !existingNotes.Any(existing => x.ArticleNotes.Trim().StartsWith(existing, StringComparison.OrdinalIgnoreCase)))
                        .ToList();

                    foreach (var product in productsToAdd)
                    {
                        var bookFinancialViewModelReserve = new BookFinancialViewModel
                        {
                            InvoiceId = 1201, // Заменет Constants.Reserve со 1201
                            Demands = 0,
                            DocumentTypId = 5,
                            Owes = PriceHelper.CalculatePriceWithTax(product.Price, product.Tax),
                            DatumF = DateOnly.FromDateTime(documentViewModel.Date.Value.ToDateTime(TimeOnly.MinValue).AddDays(10)),
                            CustomerId = documentViewModel.Building.CustomerRefId,
                            Status = PaymentStatus.Неплатено,
                            Time = DateTime.Now,
                            Description = product.ArticleNotes,
                        };
                        var bookFinancialReserve = App.FullMapper.Map<BookFinancial>(bookFinancialViewModelReserve);
                        _unitOfWork.BookFinancials.Add(bookFinancialReserve);
                    }
                }
            }

            var building = await _unitOfWork.Buildings.GetByIdAsync(x => x.Id == customer.BuildingId);
            var docEntity = await CreateCustomerDocument(customer, documentViewModel, building);

            if (documentViewModel?.Building?.BuildingProducts != null)
            {
                foreach (var buildingProduct in documentViewModel.Building.BuildingProducts.Where(x => x.PriceWithTax != 0))
                {
                    if (buildingProduct.ArticleNotes.Contains("гаража") && !customer.Garage)
                    {
                        continue;
                    }
                    CreateBook(buildingProduct, docEntity);
                }
            }

            var docViewModel = App.FullMapper.Map<DocumentViewModel>(docEntity);
            if (docViewModel.PaymentStatus != PaymentStatus.Платено && customer.Subscription.HasValue && customer.Subscription != 0 && customer.Subscription < docViewModel.TotalOutput && !string.IsNullOrEmpty(customer.Email))
            {
                SendNotificationMail(customer, docViewModel.ToDocument);
            }

            CreateBookFinancialAndReserve(docEntity, customer.Id, building.ReserveFund ?? 0, documentViewModel.PaymentDate, documentViewModel.PaymentType, documentViewModel.PaymentNumber, false);

            await _unitOfWork.SaveChangesAsync();

            if (docEntity != null)
            {
                DokumentiTest mappedDocuments = new DokumentiTest()
                {
                    Dokid = docEntity.Id.ToString(),
                    Datum = docEntity.Date.Value.ToString("yyyy-MM-dd"),
                    Broj = docEntity.Number.ToString(),
                    PartnerID = docEntity.CustomerId.ToString(),
                    Godina = docEntity.Date.Value.Year.ToString(),
                    VkupnoIz = docEntity.TotalOutput.ToString()
                };

                _context.DokumentiTest.AddRange(mappedDocuments);
                _context.SaveChanges();
            }

            return (docEntity, building);
        }

        [HttpGet]
        public async Task<IActionResult> CreateWithDate(int? id, int? buildingId, DateTime? date)
        {
            var formattedDate = date?.ToString("yyyy-MM-dd");
            return RedirectToAction("Create", new { id = id, buildingId = buildingId, date = formattedDate });
        }

        [HttpGet]
        public async Task<IActionResult> CreateCostForBuilding(int? buildingId, DateTime? date)
        {
            var documentViewModel = new DocumentViewModel();
            var now = DateTime.UtcNow;

            if (!date.HasValue)
            {
                var lastDayOfLastMonth = new DateTime(now.Year, now.Month, 1).AddDays(-1);
                documentViewModel.Date = DateOnly.FromDateTime(lastDayOfLastMonth);
            }
            else
            {
                documentViewModel.Date = DateOnly.FromDateTime(date.Value);
            }

            documentViewModel.Company = _config.Value;

            var buildings = (List<Building>)await _unitOfWork.Buildings.GetAllAsync(
                query => query.Select(b => new Building()
                {
                    Id = b.Id,
                    Name = b.Name,
                    CustomerRefId = b.CustomerRefId
                }));

            documentViewModel.Buildings = App.FullMapper.Map<List<BuildingViewModel>>(buildings);

            int targetBuildingId = buildingId ?? buildings.FirstOrDefault()?.Id ?? 0;
            documentViewModel.BuildingId = targetBuildingId;
            documentViewModel.Building = documentViewModel.Buildings.FirstOrDefault(x => x.Id == targetBuildingId) ?? new BuildingViewModel();

            if (documentViewModel.Building.BuildingProducts == null)
            {
                documentViewModel.Building.BuildingProducts = new List<BuildingProductViewModel>();
            }

            foreach (var product in documentViewModel.Building.BuildingProducts)
            {
                if (product.PriceWithTax == null) product.PriceWithTax = 0;
                if (product.Total == null) product.Total = 0;
                if (product.Tax == null) product.Tax = 0;
            }

            ViewBag.Buildings = new SelectList(buildings, "Id", "Name", documentViewModel.BuildingId);
            ViewBag.SelectedBuildingName = documentViewModel.Building?.Name;
            ViewBag.BuildingId = documentViewModel.BuildingId;

            if (documentViewModel.BuildingId.HasValue && documentViewModel.BuildingId.Value > 0)
            {
                var results = GetFilteredBookFinancials(1201, documentViewModel.BuildingId.Value).ToList();
                documentViewModel.TotalBuildingDemands = results.Where(x => !x.DontSum).Sum(x => x.Demands);
                documentViewModel.TotalBuildingOwes = results.Where(x => !x.DontSum).Sum(x => x.Owes);
            }

            return View(documentViewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(DocumentViewModel document, string actionType)
        {
            try
            {
                bool send = actionType == "send";
                ModelState.Remove(nameof(actionType));

                if (!ModelState.IsValid)
                    return View(document);

                var created = await CreateBuildingDocumentsAsync(document);

                if (created.Building == null)
                    return NotFound("Зградата не е пронајдена.");

                if (created.AlreadyExists)
                {
                    TempData["InvoiceExists"] = "За овој месец веќе постои фактура за оваа зграда.";
                    return RedirectToAction(nameof(Create), new { id = 0, buildingId = created.Building.Id });
                }

                var building = created.Building;
                var documentsToInsert = created.Documents;
                var activeCustomerIds = created.ActiveCustomerIds;

                //var mappedTestDocs = documentsToInsert.Select(d => new DokumentiTest
                //{
                //    Dokid = d.Id.ToString(),
                //    Datum = d.Date.Value.ToString("yyyy-MM-dd"),
                //    Broj = d.Number.ToString(),
                //    PartnerID = d.CustomerId.ToString(),
                //    Godina = d.Date.Value.Year.ToString(),
                //    VkupnoIz = d.TotalOutput.ToString()
                //}).ToList();

                //_context.DokumentiTest.AddRange(mappedTestDocs);
                //await _context.SaveChangesAsync();

                //HttpContext.Session.Remove("Documents");
                var allDebts = await _unitOfWork.Documents.Query()
                  .Where(x => activeCustomerIds.Contains(x.CustomerId.Value) && x.PaymentStatus != PaymentStatus.Платено)
                  .ToListAsync();
                return await ProcessPrintAndSend(documentsToInsert, building, allDebts, send);
            }
            catch (DbUpdateException ex)
            {
                return Content($"ERROR:\n\n{ex.Message}\n\n{ex.StackTrace}", "text/plain");
            }
        }

        /// <summary>
        /// Креира фактури за сите активни станари на една зграда (истата логика како Documents/Create).
        /// Се користи и од Create и од збирната фактура по група (CreateGroup).
        /// </summary>
        private async Task<(Building? Building, List<Document> Documents, List<int> ActiveCustomerIds, bool AlreadyExists)>
            CreateBuildingDocumentsAsync(DocumentViewModel document)
        {
            var building = await _unitOfWork.Buildings.GetByIdAsync(
                x => x.Id == document.BuildingId,
                inc => inc.Include(x => x.Customers)
                          .Include(x => x.BuildingProducts));

            if (building == null)
                return (null, new List<Document>(), new List<int>(), false);

            var toDocument = DocumentService.GetMonthAsString(document.Date.Value.Month) + " " + document.Date.Value.Year;
            var activeCustomers = building.Customers.Where(x => x.Inactive != true && x.Hide != true).OrderBy(x => x.OrderNumber).ToList();
            var activeCustomerIds = activeCustomers.Select(x => x.Id).ToList();

            var exists = await _unitOfWork.Documents.AnyAsync(
                x => activeCustomerIds.Contains(x.CustomerId.Value) && x.ToDocument == toDocument);

            if (exists)
                return (building, new List<Document>(), activeCustomerIds, true);

            var lastDocument = await _unitOfWork.Documents.Query().OrderByDescending(x => x.Id).FirstOrDefaultAsync();

            int currentMaxNumber = lastDocument?.Number ?? 0;



            var documentsToInsert = new List<Document>();
            bool hasSetCost = activeCustomers.Any(x => x.SetCost);

            foreach (var customer in activeCustomers)
            {
                var productsForCustomer = GetProductsForCustomer(document.Building?.BuildingProducts, customer, hasSetCost);
                if (!productsForCustomer.Any())
                {
                    continue;
                }
                currentMaxNumber++;
                var docEntity = CreateCustomerDocumentInMemory(customer, document, building, currentMaxNumber);

                foreach (var buildingProduct in productsForCustomer)
                {
                    if (buildingProduct.ArticleNotes?.Contains("гаража") == true && !customer.Garage)
                        continue;
                    CreateBook(buildingProduct, docEntity);
                }
                docEntity.TotalOutput = MathF.Round(docEntity.Books.Sum(b => b.Total ?? 0f), MidpointRounding.AwayFromZero);
                if (customer.Subscription.HasValue && customer.Subscription != 0 && customer.Subscription >= docEntity.TotalOutput)
                {
                    customer.Subscription -= (int)docEntity.TotalOutput.Value;
                    docEntity.PaymentStatus = PaymentStatus.Платено;
                    docEntity.PaymentType = PaymentType.Subscription;
                    docEntity.Description = "од Претплата за " + docEntity.ToDocument;
                    docEntity.PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow);
                    _unitOfWork.Customers.Update(customer);
                }
                else
                {
                    docEntity.PaymentStatus = PaymentStatus.Неплатено;
                }
                documentsToInsert.Add(docEntity);

                _unitOfWork.Documents.Add(docEntity);
                await _unitOfWork.SaveChangesAsync();
                CreateBookFinancialAndReserve(docEntity, customer.Id, building.ReserveFund ?? 0, docEntity.PaymentDate, docEntity.PaymentType, "", true);
            }
            await _unitOfWork.SaveChangesAsync();

            return (building, documentsToInsert, activeCustomerIds, false);
        }

        // =====================================================================
        // КРЕИРАЈ ЗБИРНА ЗА ФИРМИ (Customers со ActivityId = 1)
        // Директно се прикажуваат фирмите со „Секој месец“ (EveryMonth); другите се додаваат со пребарување.
        // Ставките се од последната фактура на фирмата (Books од последниот Document).
        // =====================================================================

        /// <summary>Убаво име за PDF: „Име - 12.2026.pdf“ (без забранети знаци).</summary>
        private static string PdfFileName(string? name, DateOnly? date)
        {
            var clean = System.Text.RegularExpressions.Regex.Replace(name ?? "Фактура", @"[\\/:*?""<>|]+", " ");
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s+", " ").Trim();
            if (string.IsNullOrEmpty(clean)) clean = "Фактура";
            return date.HasValue ? $"{clean} - {date.Value:MM.yyyy}.pdf" : $"{clean}.pdf";
        }

        private static bool IsGrossPriceRow(string? notes)
        {
            var n = notes?.ToLowerInvariant() ?? "";
            return n.Contains("потрошена електрична енергија")
                || n.Contains("одржување на лифт")
                || n.Contains("гаража");
        }

        private static string StripMonthSuffix(string? notes) =>
            System.Text.RegularExpressions.Regex.Replace(notes ?? "", @"\s\d{2}\.\d{4}$", "").Trim();

        private const int FirmActivityId = 1;

        /// <summary>Фирмите „Секој месец“ (ActivityId = 1, EveryMonth) со ставките од последната фактура.</summary>
        [HttpGet]
        public async Task<IActionResult> FirmsForInvoice()
        {
            return Json(await BuildFirmsForInvoiceAsync(c => c.EveryMonth));
        }

        /// <summary>Една фирма (додадена од пребарувањето) со ставките од последната фактура.</summary>
        [HttpGet]
        public async Task<IActionResult> FirmForInvoice(int id)
        {
            var firm = (await BuildFirmsForInvoiceAsync(c => c.Id == id)).FirstOrDefault();
            return firm == null ? NotFound() : Json(firm);
        }

        /// <summary>Пребарување фирми (ActivityId = 1) по име или објект – за додавање во збирната.</summary>
        [HttpGet]
        public async Task<IActionResult> FirmSearch(string? q)
        {
            q = q?.Trim();
            if (string.IsNullOrEmpty(q) || q.Length < 2)
                return Json(Array.Empty<object>());

            var firms = await _unitOfWork.Customers.Query()
                .AsNoTracking()
                .Where(c => c.ActivityId == FirmActivityId && c.Inactive != true &&
                            ((c.CustomerInfo != null && c.CustomerInfo.Contains(q)) ||
                             (c.Building != null && c.Building.Name != null && c.Building.Name.Contains(q))))
                .OrderBy(c => c.CustomerInfo)
                .Take(20)
                .Select(c => new
                {
                    id = c.Id,
                    name = c.CustomerInfo,
                    building = c.Building != null ? c.Building.Name : null,
                    everyMonth = c.EveryMonth
                })
                .ToListAsync();

            return Json(firms);
        }

        private async Task<List<object>> BuildFirmsForInvoiceAsync(System.Linq.Expressions.Expression<Func<Customer, bool>> filter)
        {
            var firms = await _unitOfWork.Customers.Query()
                .AsNoTracking()
                .Where(c => c.ActivityId == FirmActivityId && c.Inactive != true)
                .Where(filter)
                .Select(c => new { c.Id, c.CustomerInfo, c.BuildingId, c.EveryMonth, BuildingName = c.Building != null ? c.Building.Name : null })
                .ToListAsync();

            var firmIds = firms.Select(f => f.Id).ToList();

            // Последниот документ по фирма
            var firmDocs = await _unitOfWork.Documents.Query()
                .AsNoTracking()
                .Where(d => d.CustomerId.HasValue && firmIds.Contains(d.CustomerId.Value))
                .Select(d => new { d.Id, CustomerId = d.CustomerId!.Value, d.Date })
                .ToListAsync();

            var lastDocIds = firmDocs
                .GroupBy(d => d.CustomerId)
                .Select(g => g.OrderByDescending(d => d.Date).ThenByDescending(d => d.Id).First().Id)
                .ToList();

            var lastDocs = await _unitOfWork.Documents.Query()
                .AsNoTracking()
                .Include(d => d.Books)
                .Where(d => lastDocIds.Contains(d.Id))
                .ToListAsync();

            var result = firms
                .Select(f =>
                {
                    var doc = lastDocs.FirstOrDefault(d => d.CustomerId == f.Id);
                    var rows = (doc?.Books ?? new List<Book>())
                        .Where(b => !b.Hide && !string.IsNullOrWhiteSpace(b.ArticleNotes))
                        .OrderBy(b => b.Id)
                        .Select(b => new
                        {
                            notes = StripMonthSuffix(b.ArticleNotes),
                            unit = string.IsNullOrWhiteSpace(b.UnitOfMeasurement) ? "бр." : b.UnitOfMeasurement,
                            quantity = b.Quantity ?? 1,
                            tax = b.Tax ?? 0,
                            // Цена без ДДВ (за струја/лифт/гаража: бруто / 1,18 – исто што се гледа на фактурата)
                            price = (float)Math.Round(b.Price ?? 0, 2)
                        })
                        .ToList();

                    return new
                    {
                        id = f.Id,
                        name = f.CustomerInfo,
                        building = f.BuildingName,
                        everyMonth = f.EveryMonth,
                        hasBuilding = f.BuildingId.HasValue,
                        lastNumber = doc?.Number,
                        lastDate = doc?.Date?.ToString("dd.MM.yyyy"),
                        rows
                    };
                })
                .OrderBy(x => x.name)
                .ToList<object>();

            return result;
        }

        /// <summary>
        /// Креира фактура за ЕДНА фирма (модалот ги вика една по една) – исто како „Поединечна за станар“.
        /// print: PDF.  send: е-пошта (ако има) + PDF; платена од претплата -> ниту праќање ниту PDF.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateFirmInvoice(int customerId, DateOnly date, string actionType, List<FirmInvoiceRow>? rows)
        {
            bool send = actionType == "send";

            try
            {
                var customer = await _unitOfWork.Customers.Query()
                    .AsNoTracking()
                    .Where(c => c.Id == customerId)
                    .Select(c => new { c.Id, c.CustomerInfo, c.BuildingId })
                    .FirstOrDefaultAsync();

                if (customer == null)
                    return Json(new { ok = false, message = "Фирмата не е пронајдена." });

                if (!customer.BuildingId.HasValue)
                    return Json(new { ok = false, message = "Фирмата нема објект (зграда) – фактурата не може да се креира." });

                // Фирмите може да имаат повеќе фактури во ист месец – нема проверка за дупликати.

                var products = new List<BuildingProductViewModel>();

                foreach (var row in rows ?? new List<FirmInvoiceRow>())
                {
                    if (string.IsNullOrWhiteSpace(row.Notes))
                        continue;

                    float price = ParseAmount(row.Price) ?? 0;
                    float tax = ParseAmount(row.Tax) ?? 0;

                    if (price <= 0)
                        continue;

                    // струја/лифт/гаража: во формата се внесува бруто цена (калкулаторот ја дели со 1,18)
                    float formPrice = IsGrossPriceRow(row.Notes) ? price * 1.18f : price;

                    // исто како JS во „Поединечна за станар“
                    float priceWithTax = tax == 0 ? formPrice : formPrice + formPrice * tax / 100;

                    products.Add(new BuildingProductViewModel
                    {
                        Id = 0,
                        BuildingId = customer.BuildingId.Value,
                        ArticleNotes = row.Notes.Trim(),
                        UnitOfMeasurement = string.IsNullOrWhiteSpace(row.Unit) ? "бр." : row.Unit.Trim(),
                        Quantity = ParseAmount(row.Quantity) ?? 1,
                        Input = 0,
                        Output = 0,
                        Tax = tax,
                        Price = formPrice,
                        Total = 0,
                        PriceWithTax = (float)Math.Round(priceWithTax, 2),
                        PriceWithTaxTotal = (float)Math.Round(priceWithTax, 2)
                    });
                }

                if (!products.Any())
                    return Json(new { ok = false, message = "Нема ставки со цена – прескокнато." });

                // „ММ.гггг“ на крајот од секоја ставка (како во Create)
                AppendMonthToArticleNotes(products, date);

                var documentViewModel = new DocumentViewModel
                {
                    CustomerId = customerId,
                    BuildingId = customer.BuildingId,
                    Date = date,
                    Building = new BuildingViewModel
                    {
                        Id = customer.BuildingId.Value,
                        BuildingProducts = products
                    }
                };

                var (docEntity, building) = await CreateInvoiceForCustomerAsync(documentViewModel);
                HttpContext.Session.Remove("Documents");

                var docs = new List<Document> { docEntity };
                Response.Headers["X-Invoice-Ids"] = docEntity.Id.ToString();

                if (send)
                {
                    if (docEntity.PaymentStatus == PaymentStatus.Платено)
                        return Json(new { ok = true, message = $"Фактура бр. {docEntity.Number} – платена од претплата, не е пратена ниту печатена." });

                    var email = docEntity.Customer?.Email
                        ?? (await _unitOfWork.Customers.GetByIdAsync(x => x.Id == customerId))?.Email;

                    if (!string.IsNullOrWhiteSpace(email))
                    {
                        var mailResult = await ProcessPrintAndSend(docs, building, new List<Document>(), true, generatePdf: false);
                        if (mailResult is ContentResult mailError)
                        {
                            return Json(new
                            {
                                ok = false,
                                ids = docEntity.Id.ToString(),
                                message = $"Фактура бр. {docEntity.Number} креирана, но грешка при праќање: " +
                                          mailError.Content?.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))
                            });
                        }
                        Response.Headers["X-Invoice-Sent"] = "1";
                    }
                }

                var pdf = await PrintDocuments(docs, building, false);

                if (pdf is FileContentResult file)
                {
                    file.FileDownloadName = PdfFileName(customer.CustomerInfo, date);
                    Response.Headers["X-Invoice-Number"] = docEntity.Number?.ToString() ?? "";
                    return file;
                }

                return Json(new { ok = false, ids = docEntity.Id.ToString(), message = $"Фактура бр. {docEntity.Number} креирана, но PDF не е направен." });
            }
            catch (Exception ex)
            {
                return Json(new { ok = false, message = "Грешка: " + (ex.InnerException?.Message ?? ex.Message) });
            }
        }

        /// <summary>PDF за веќе креирана фактура на фирма (се отвора во нов таб).</summary>
        [HttpGet]
        public async Task<IActionResult> PrintFirmInvoice(int id)
        {
            var document = await _unitOfWork.Documents.Query()
                .Include(x => x.Books)
                .Include(x => x.Customer)
                .FirstOrDefaultAsync(x => x.Id == id);

            if (document?.Customer?.BuildingId == null)
                return Content("Нема фактура за печатење.", "text/plain; charset=utf-8");

            var building = await _unitOfWork.Buildings.GetByIdAsync(
                x => x.Id == document.Customer.BuildingId,
                inc => inc.Include(x => x.Customers));

            var result = await PrintDocuments(new List<Document> { document }, building!, false);

            if (result is FileContentResult file)
            {
                var name = PdfFileName(document.Customer.CustomerInfo, document.Date);
                file.FileDownloadName = null;
                Response.Headers["Content-Disposition"] =
                    $"inline; filename=\"invoice.pdf\"; filename*=UTF-8''{Uri.EscapeDataString(name)}";
                return file;
            }

            return Content("PDF не може да се направи.", "text/plain; charset=utf-8");
        }

        // =====================================================================
        // ЗБИРНА ФАКТУРА ПО ГРУПА (модал: Група 1–4)
        // =====================================================================

        /// <summary>Згради од една група (за модалот).</summary>
        [HttpGet]
        public async Task<IActionResult> GroupBuildings(int group)
        {
            var buildings = await _unitOfWork.Buildings.GetAllAsync(q => q
                .Where(b => b.BuildingGroup == group)
                .OrderBy(b => b.Name)
                .Select(b => new Building { Id = b.Id, Name = b.Name }));

            return Json(buildings.Select(b => new { id = b.Id, name = b.Name }));
        }

        /// <summary>
        /// Збирна по група – ЕДНА зграда (модалот ги вика зградите една по една).
        /// Исто како Create:
        ///  - print: зачувај и врати PDF за зградата (сите фактури)
        ///  - send:  зачувај, прати е-пошта САМО на неплатените што имаат е-пошта,
        ///           PDF САМО за неплатените (платените од претплата ниту се праќаат ниту се печатат)
        /// Враќа PDF, или JSON { ok, message } кога нема што да се печати / има проблем.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateGroupBuilding(int buildingId, DateOnly date, string actionType, string? electricity, List<GroupExtraField>? extras)
        {
            bool send = actionType == "send";

            try
            {
                var products = await GetDefaultProductsForBuildingAsync(buildingId, date);

                if (products.Building == null)
                    return Json(new { ok = false, message = "Зградата не е пронајдена." });

                string note = "";
                var amount = ParseAmount(electricity);

                if (amount.HasValue && amount.Value > 0)
                {
                    var electricityRow = products.Products.FirstOrDefault(p =>
                        p.ArticleNotes != null &&
                        p.ArticleNotes.Contains("потрошена електрична енергија", StringComparison.OrdinalIgnoreCase));

                    if (electricityRow == null)
                        note = "Нема ред „потрошена електрична енергија“ – струјата не е внесена. ";
                    else
                        electricityRow.Total = amount.Value;
                }

                // Нови полиња од „+“ – само за оваа фактура (како нов ред во Create, не се зачувуваат кај зградата)
                foreach (var extra in extras ?? new List<GroupExtraField>())
                {
                    if (string.IsNullOrWhiteSpace(extra.Notes))
                        continue;

                    float extraPrice = ParseAmount(extra.Price) ?? 0;
                    float extraTotal = ParseAmount(extra.Total) ?? 0;

                    if (extraPrice <= 0 && extraTotal <= 0)
                        continue;

                    products.Products.Add(new BuildingProductViewModel
                    {
                        Id = 0,
                        BuildingId = products.Building.Id,
                        IsNew = true,
                        ArticleNotes = extra.Notes.Trim(),
                        UnitOfMeasurement = "бр.",
                        Quantity = 1,
                        Input = 0,
                        Output = 0,
                        Tax = ParseAmount(extra.Tax) ?? 0,
                        Price = extraPrice,
                        Total = extraTotal,
                        PriceWithTax = 0
                    });
                }

                // Исто како Create при избор на датум: на крајот од секоја ставка „ММ.гггг“
                // (пр. 31.12.2026 -> „Чистење на влез за 12.2026“)
                AppendMonthToArticleNotes(products.Products, date);

                // Исто како JS во Create ("init"): PriceWithTax / PriceWithTaxTotal по ред
                PrepareProductsLikeCreateForm(products.Products, products.CustomerCount);

                var document = new DocumentViewModel
                {
                    BuildingId = products.Building.Id,
                    Date = date,
                    Building = new BuildingViewModel
                    {
                        Id = products.Building.Id,
                        Name = products.Building.Name,
                        BuildingProducts = products.Products
                    }
                };

                var created = await CreateBuildingDocumentsAsync(document);

                if (created.AlreadyExists)
                    return Json(new { ok = false, message = note + "За овој месец веќе постои фактура – прескокнато." });

                if (!created.Documents.Any())
                    return Json(new { ok = false, message = note + "Нема фактури (нема активни станари / артикли со цена)." });

                var building = created.Building!;
                var documentsForPdf = created.Documents;

                if (send)
                {
                    // Само неплатените (платените од претплата не се ни праќаат ни печатат)
                    var unpaid = created.Documents
                        .Where(d => d.PaymentStatus != PaymentStatus.Платено)
                        .ToList();

                    var toMail = unpaid
                        .Where(d => !string.IsNullOrWhiteSpace(
                            d.Customer?.Email ?? building.Customers.FirstOrDefault(c => c.Id == d.CustomerId)?.Email))
                        .ToList();

                    if (toMail.Any())
                    {
                        var mailResult = await ProcessPrintAndSend(toMail, building, new List<Document>(), true, generatePdf: false);
                        if (mailResult is ContentResult mailError)
                        {
                            return Json(new
                            {
                                ok = false,
                                message = note + $"Креирани {created.Documents.Count} фактури, но грешка при праќање: " +
                                          mailError.Content?.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))
                            });
                        }
                    }

                    documentsForPdf = unpaid;

                    if (!documentsForPdf.Any())
                        return Json(new { ok = true, message = note + $"Креирани {created.Documents.Count} фактури – сите се платени од претплата, нема PDF." });
                }

                var pdfIds = string.Join(",", documentsForPdf.Select(d => d.Id));
                Response.Headers["X-Invoice-Ids"] = pdfIds;

                var pdf = await ProcessPrintAndSend(documentsForPdf, building, new List<Document>(), false);

                if (pdf is FileContentResult file)
                {
                    file.FileDownloadName = PdfFileName(building.Name, date);
                    Response.Headers["X-Invoices-Created"] = created.Documents.Count.ToString();
                    Response.Headers["X-Invoices-Printed"] = documentsForPdf.Count.ToString();
                    if (!string.IsNullOrEmpty(note))
                        Response.Headers["X-Invoice-Note"] = Uri.EscapeDataString(note.Trim());
                    return file;
                }

                var pdfError = (pdf as ContentResult)?.Content;
                return Json(new
                {
                    ok = false,
                    ids = pdfIds,
                    message = note + $"Креирани {created.Documents.Count} фактури, но грешка при PDF: " +
                              pdfError?.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))
                });
            }
            catch (Exception ex)
            {
                return Json(new { ok = false, message = "Грешка: " + (ex.InnerException?.Message ?? ex.Message) });
            }
        }

        /// <summary>Полињата (артиклите) на зградата – за копчето „+“ во модалот за збирна.</summary>
        [HttpGet]
        public async Task<IActionResult> GroupBuildingProducts(int buildingId)
        {
            var building = await _unitOfWork.Buildings.GetByIdAsync(
                x => x.Id == buildingId,
                inc => inc.Include(x => x.BuildingProducts).Include(x => x.Customers));

            if (building == null)
                return NotFound();

            return Json(await BuildingFieldsJsonAsync(building));
        }

        private async Task<object> BuildingFieldsJsonAsync(Building building)
        {
            bool own = building.BuildingProducts != null && building.BuildingProducts.Any();

            var products = own
                ? building.BuildingProducts!.OrderBy(x => x.Id)
                    .Select(x => new { notes = x.ArticleNotes, tax = x.Tax, price = x.Price, priceWithTax = x.PriceWithTax, total = x.Total })
                    .ToList<object>()
                : (await _unitOfWork.Products.GetAllAsync())
                    .Select(x => App.FullMapper.Map<BuildingProductViewModel>(x))
                    .Select(x => new { notes = x.ArticleNotes, tax = x.Tax, price = x.Price, priceWithTax = x.PriceWithTax, total = x.Total })
                    .ToList<object>();

            int customerCount = building.Customers?.Count(x => !x.Hide && x.Inactive != true) ?? 0;

            return new { own, products, customerCount };
        }

        /// <summary>
        /// PDF за веќе креираните фактури на една зграда од збирната (се отвора во нов таб).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> PrintGroupBuilding(int buildingId, string ids)
        {
            var idList = (ids ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out var id) ? id : 0)
                .Where(x => x > 0)
                .ToList();

            var building = await _unitOfWork.Buildings.GetByIdAsync(
                x => x.Id == buildingId,
                inc => inc.Include(x => x.Customers));

            if (building == null || !idList.Any())
                return Content("Нема фактури за печатење.", "text/plain; charset=utf-8");

            var documents = await _unitOfWork.Documents.Query()
                .Include(x => x.Books)
                .Include(x => x.Customer)
                .Where(x => idList.Contains(x.Id))
                .OrderBy(x => x.Number)
                .ToListAsync();

            if (!documents.Any())
                return Content("Нема фактури за печатење.", "text/plain; charset=utf-8");

            var result = await ProcessPrintAndSend(documents, building, new List<Document>(), false);

            // Да се отвори во прелистувачот (inline), не само да се симне
            if (result is FileContentResult file && !string.IsNullOrEmpty(file.FileDownloadName))
            {
                var name = PdfFileName(building.Name, documents.First().Date);
                file.FileDownloadName = null;
                Response.Headers["Content-Disposition"] =
                    $"inline; filename=\"invoices.pdf\"; filename*=UTF-8''{Uri.EscapeDataString(name)}";
            }

            return result;
        }

        /// <summary>
        /// Стандардните артикли на зградата – исто како Create (GET) за Збирна (id = 0).
        /// </summary>
        private async Task<(Building? Building, List<BuildingProductViewModel> Products, int CustomerCount)>
            GetDefaultProductsForBuildingAsync(int buildingId, DateOnly date)
        {
            var building = await _unitOfWork.Buildings.GetByIdAsync(
                x => x.Id == buildingId,
                inc => inc.Include(x => x.Customers).Include(x => x.BuildingProducts));

            if (building == null)
                return (null, new List<BuildingProductViewModel>(), 0);

            List<BuildingProductViewModel> products;

            if (building.BuildingProducts != null && building.BuildingProducts.Any())
            {
                products = App.FullMapper.Map<List<BuildingProductViewModel>>(building.BuildingProducts);
            }
            else
            {
                products = App.FullMapper.Map<List<BuildingProductViewModel>>(await _unitOfWork.Products.GetAllAsync());

                foreach (var product in products.Where(p => p.ArticleNotes != null && p.ArticleNotes.ToLower().Contains("резервен")))
                {
                    if (building.ReserveFund != null)
                        product.Price = building.ReserveFund.Value;
                }
            }

            foreach (var product in products)
            {
                product.Id = 0;
                if (product.PriceWithTax == null) product.PriceWithTax = 0;
                if (product.Total == null) product.Total = 0;
            }

            // Ист број на станари како во формата Create
            int customerCount = building.Customers?
                .Count(x => !x.Hide && x.Inactive != true && x.ActiveDatum.HasValue && x.ActiveDatum <= date) ?? 0;

            return (building, products, customerCount);
        }

        /// <summary>
        /// Ги пополнува PriceWithTax / PriceWithTaxTotal исто како JS-от calculatePrice() во Create.
        /// </summary>
        private static void PrepareProductsLikeCreateForm(List<BuildingProductViewModel> products, int customerCount)
        {
            foreach (var product in products)
            {
                float total = product.Total ?? 0;
                float price = product.Price;
                float tax = total > 0 ? 0 : (product.Tax ?? 0);

                if (total > 0)
                {
                    price = customerCount > 0 ? total / customerCount : total;
                    product.Price = price;
                }

                string notes = product.ArticleNotes?.ToLowerInvariant() ?? "";
                bool grossRow = notes.Contains("потрошена електрична енергија")
                             || notes.Contains("одржување на лифт")
                             || notes.Contains("гаража");

                float priceWithTax = (total <= 0 && grossRow) || tax == 0
                    ? price
                    : price + (price * tax / 100);

                product.PriceWithTax = (float)Math.Round(priceWithTax, 2);
                product.PriceWithTaxTotal = (float)Math.Round(priceWithTax, 2);
            }
        }

        /// <summary>
        /// Како JS-от во Create: стар „ММ.гггг“ на крајот се трга, се додава новиот.
        /// </summary>
        private static void AppendMonthToArticleNotes(List<BuildingProductViewModel> products, DateOnly date)
        {
            string monthYear = date.ToString("MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);

            foreach (var product in products)
            {
                if (string.IsNullOrWhiteSpace(product.ArticleNotes))
                    continue;

                var notes = System.Text.RegularExpressions.Regex.Replace(product.ArticleNotes, @"\s\d{2}\.\d{4}$", "");
                product.ArticleNotes = notes.Trim() + " " + monthYear;
            }
        }

                private static float? ParseAmount(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var normalized = value.Trim().Replace(" ", "").Replace(",", ".");

            return float.TryParse(normalized, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount)
                ? amount
                : null;
        }

        private Document CreateCustomerDocumentInMemory(Customer customer, DocumentViewModel document, Building building, int number)
        {
            var documentCustomer = new DocumentViewModel
            {
                CustomerId = customer.Id,
                Number = number,
                Date = document.Date,
                ToDocument = DocumentService.GetMonthAsString(document.Date.Value.Month) + " " + document.Date.Value.Year,
                Description = building.Name,
                CreatedTime = DateTime.UtcNow,
                DateReceived = DateOnly.FromDateTime(document.Date.Value.ToDateTime(TimeOnly.MinValue).AddDays(10)),
                TotalInput = 0
            };

            var calculator = new PriceCalculator(building.Customers.ToList());
            var tempBuildingProducts = GetProductsForCustomer(document.Building?.BuildingProducts, customer, building.Customers.Any(x => x.SetCost));

            // Create / збирна: Вк.распл. веќе е со ДДВ -> не додавај ДДВ повторно
            calculator.CalculatePrices(tempBuildingProducts, customer, totalIncludesTax: true);

            //if (tempBuildingProducts != null)
            //{
            //    documentCustomer.TotalOutput = calculator.CalculateTotalPriceWithTaxSum(tempBuildingProducts);
            //}

            var docEntity = App.FullMapper.Map<Document>(documentCustomer);



            return docEntity;
        }

        private void CreateBook(BuildingProductViewModel book, Document docEntity)
        {
            var bookEntity = new BookViewModel
            {
                DocId = docEntity.Id,
                Output = 1,
                Input = 0,
                Quantity = book.Quantity,

                PriceWithTax = book.PriceWithTaxTotal,

                Price = book.Price,

                Tax = book.Tax,

                Total = book.PriceWithTaxTotal,

                ArticleNotes = book.ArticleNotes,
                UnitOfMeasurement = book.UnitOfMeasurement,
            };

            var entityBook = App.FullMapper.Map<Book>(bookEntity);
            docEntity.Books.Add(entityBook);
        }

        private void CreateBookFinancialAndReserveInMemory(
         Document docEntity,
         decimal reserveFundAmount,
         DocumentViewModel document,
         List<BookFinancial> bookFinancials)
        {
            if (document.PaymentStatus == PaymentStatus.Платено)
            {
                // Главен финансиски запис за фактурата
                bookFinancials.Add(new BookFinancial
                {
                    Document = docEntity,
                    CustomerId = docEntity.CustomerId,
                    InvoiceId = (int)InvoiceTyp.Recieve,
                    Owes = 0,
                    Demands = docEntity.TotalOutput ?? 0,
                    PaymentType = document.PaymentType,
                    PaymentNumber = document.PaymentNumber,
                    PaymentDate = document.PaymentDate,
                    DatumF = docEntity.DateReceived,
                    Status = docEntity.PaymentStatus,
                    Time = DateTime.UtcNow
                });
            }
            else
            {
                // Главен финансиски запис за фактурата
                bookFinancials.Add(new BookFinancial
                {
                    Document = docEntity,
                    CustomerId = docEntity.CustomerId,
                    InvoiceId = (int)InvoiceTyp.Recieve,
                    Owes = docEntity.TotalOutput ?? 0,
                    Demands = 0,
                    PaymentType = document.PaymentType,
                    PaymentNumber = document.PaymentNumber,
                    PaymentDate = document.PaymentDate,
                    DatumF = docEntity.DateReceived,
                    Status = docEntity.PaymentStatus,
                    Time = DateTime.UtcNow
                });
            }
            // Доколку има резервен фонд, се внесува во BookFinancials со InvoiceId = 1201
            if (reserveFundAmount > 0)
            {
                bookFinancials.Add(new BookFinancial
                {
                    Document = docEntity,
                    CustomerId = docEntity.CustomerId,
                    InvoiceId = 1201,
                    Owes = (double)reserveFundAmount,
                    Demands = 0,
                    PaymentType = document.PaymentType,
                    PaymentNumber = document.PaymentNumber,
                    PaymentDate = document.PaymentDate,
                    DatumF = docEntity.DateReceived,
                    Status = docEntity.PaymentStatus,
                    Time = DateTime.UtcNow
                });
            }
        }

        //private void CreateSpecialInvoiceInMemory(DocumentViewModel document, List<Document> documents)
        //{
        //    if (document.BuildingSpecialInvoice != null && document.BuildingSpecialInvoice.Any(x => x.IsSelected))
        //    {
        //        foreach (var special in document.BuildingSpecialInvoice.Where(x => x.IsSelected))
        //        {
        //            var specialDoc = new Document
        //            {
        //                CustomerId = special.CustomerId,
        //                Date = document.Date,
        //                ToDocument = DocumentService.GetMonthAsString(document.Date.Value.Month) + " " + document.Date.Value.Year,
        //                TotalOutput = special.Amount,
        //                PaymentStatus = PaymentStatus.Неплатено,
        //                Description = "Специјална фактура - " + special.Description
        //            };
        //            documents.Add(specialDoc);
        //        }
        //    }
        //}
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var document = await _unitOfWork.Documents.GetByIdAsync(
                d => d.Id == id,
                q => q.Include(d => d.Books)
            );

            if (document == null)
                return NotFound();

            return View(document);
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(Document model)
        {
            // =========================================================
            // REMOVE NAVIGATION PROPERTY VALIDATION ERRORS
            // =========================================================

            foreach (var key in ModelState.Keys
                .Where(x =>
                    x.Contains(".Document", StringComparison.OrdinalIgnoreCase) ||
                    x.Contains(".Article", StringComparison.OrdinalIgnoreCase) ||
                    x.Contains("Customer", StringComparison.OrdinalIgnoreCase))
                .ToList())
            {
                ModelState.Remove(key);
            }


            // =========================================================
            // VALIDATE MODEL
            // =========================================================

            if (!ModelState.IsValid)
                return View(model);


            // =========================================================
            // LOAD EXISTING DOCUMENT
            // =========================================================

            var document = await _unitOfWork.Documents.GetByIdAsync(
                x => x.Id == model.Id,
                q => q.Include(x => x.Books)
            );

            if (document == null)
                return NotFound();


            // =========================================================
            // UPDATE DOCUMENT
            // =========================================================

            document.Number = model.Number;
            document.Date = model.Date;
            document.ToDocument = model.ToDocument;
            document.Description = model.Description;
            document.PaymentDescription = model.PaymentDescription;
            document.DateReceived = model.DateReceived;
            document.PaymentNumber = model.PaymentNumber;
            document.TotalInput = model.TotalInput;
            document.PaymentStatus = model.PaymentStatus;
            document.PaymentType = model.PaymentType;
            document.PaymentDate = model.PaymentDate;
            document.DateTimeChanged = DateTime.Now;


            // =========================================================
            // BOOKS
            // =========================================================

            var existingBooks = document.Books?.ToList()
                ?? new List<Book>();

            var submittedBooks = model.Books?.ToList()
                ?? new List<Book>();


            // This will contain the REAL document total.
            double documentTotal = 0;


            // =========================================================
            // UPDATE / ADD BOOKS
            // =========================================================

            foreach (var submittedBook in submittedBooks)
            {
                Book? book;


                // =====================================================
                // EXISTING BOOK
                // =====================================================

                if (submittedBook.Id > 0)
                {
                    book = existingBooks
                        .FirstOrDefault(x => x.Id == submittedBook.Id);

                    // Do not update a book that does not belong
                    // to this document.
                    if (book == null)
                        continue;


                    book.ArticleId = submittedBook.ArticleId;
                    book.Input = submittedBook.Input;
                    book.Output = submittedBook.Output;
                    book.Quantity = submittedBook.Quantity;
                    book.Price = submittedBook.Price;
                    book.Tax = submittedBook.Tax;
                    book.ArticleNotes = submittedBook.ArticleNotes;
                    book.UnitOfMeasurement = submittedBook.UnitOfMeasurement;
                    book.Hide = submittedBook.Hide;
                }


                // =====================================================
                // NEW BOOK
                // =====================================================

                else
                {
                    book = new Book
                    {
                        DocId = document.Id,

                        ArticleId = submittedBook.ArticleId,
                        Input = submittedBook.Input,
                        Output = submittedBook.Output,

                        Quantity = submittedBook.Quantity,
                        Price = submittedBook.Price,
                        Tax = submittedBook.Tax,

                        ArticleNotes = submittedBook.ArticleNotes,
                        UnitOfMeasurement = submittedBook.UnitOfMeasurement,

                        Hide = submittedBook.Hide
                    };

                    _unitOfWork.Books.Add(book);
                }


                // =====================================================
                // CALCULATE TOTAL
                // =====================================================
                //
                // Quantity = 1
                // Price    = 95
                // Tax      = 18
                //
                // 1 × 95 = 95
                // 18% of 95 = 17.10
                // Total = 112.10
                //
                // IMPORTANT:
                // We DO NOT use submittedBook.Total.
                //


                double quantity =
                    (double)(book.Quantity ?? 0);

                double price =
                    (double)(book.Price ?? 0);

                double tax =
                    (double)(book.Tax ?? 0);


                double calculatedTotal =
                    quantity *
                    price *
                    (1.0 + tax / 100.0);


                // Round Book.Total to 2 decimal places
                float bookTotal =
                    (float)Math.Round(
                        calculatedTotal,
                        2,
                        MidpointRounding.AwayFromZero
                    );


                // Save the calculated value
                book.Total = bookTotal;

                book.PriceWithTax = bookTotal;


                // Add to document total
                documentTotal += bookTotal;


                // Update existing book
                if (book.Id > 0)
                {
                    _unitOfWork.Books.Update(book);
                }
            }


            // =========================================================
            // DELETE REMOVED BOOKS
            // =========================================================

            var submittedBookIds = submittedBooks
                .Where(x => x.Id > 0)
                .Select(x => x.Id)
                .ToHashSet();


            var booksToDelete = existingBooks
                .Where(x => !submittedBookIds.Contains(x.Id))
                .ToList();


            if (booksToDelete.Any())
            {
                _unitOfWork.Books.DeleteRange(booksToDelete);
            }


            // =========================================================
            // DOCUMENT TOTAL
            // =========================================================
            //
            // Example:
            //
            // 400.20
            // + 559.30
            // = 959.50
            //
            // 959.50 -> 960
            //
            // 959.30 -> 959
            //


            document.TotalOutput =
                (int)Math.Round(
                    documentTotal,
                    MidpointRounding.AwayFromZero
                );


            // =========================================================
            // UPDATE DOCUMENT
            // =========================================================

            _unitOfWork.Documents.Update(document);


            // =========================================================
            // SAVE
            // =========================================================

            await _unitOfWork.SaveChangesAsync();

            var docToUpdate = _context.DokumentiTest.FirstOrDefault(x => x.Dokid == document.Id.ToString());
            if (docToUpdate != null)
            {
                docToUpdate.Dokid = document.Id.ToString();
                docToUpdate.Datum = document.Date.Value.ToString("yyyy-MM-dd");
                docToUpdate.Broj = document.Number.ToString();
                docToUpdate.PartnerID = document.CustomerId.ToString();
                docToUpdate.Godina = document.Date.Value.Year.ToString();
                docToUpdate.VkupnoIz = document.TotalOutput.ToString();

                _context.DokumentiTest.Update(docToUpdate);
                await _context.SaveChangesAsync();
            }

            // =========================================================
            // REDIRECT
            // =========================================================

            return RedirectToAction(
                nameof(Edit),
                new { id = document.Id }
            );
        }

        private List<BuildingProductViewModel> GetProductsForCustomer(List<BuildingProductViewModel> baseProducts, Customer customer, bool hasSetCost)
        {
            if (baseProducts == null) return new List<BuildingProductViewModel>();

            var filtered = baseProducts.Where(x => x.PriceWithTax != 0).ToList();

            if (hasSetCost && !customer.SetCost)
                filtered = filtered.Where(x => !x.IsNew).ToList();

            if (!customer.PresmetajAdministrativniTrosoci)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("административни трошоци", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajKomunalnaTaksaJavnoOsvetluvanje)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("комунална такса за јавно осветлување", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajOdrzuvanjeLift)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("одржување на лифт", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajOdrzuvanjeSmetki)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("одржување на сметки", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajPotrosenaElektricnaEnergija)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("потрошена електрична енергија", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajRezervenFond)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("резервен фонд", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajUpravitel)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("управител", StringComparison.OrdinalIgnoreCase) == true);

            if (!customer.PresmetajCistenjeVlez)
                filtered.RemoveAll(x => x.ArticleNotes?.Contains("чистење на влез", StringComparison.OrdinalIgnoreCase) == true);

            return filtered;
        }
        public async Task<IActionResult> ProcessPrintAndSend(
      List<Document> documents,
      Building building,
      List<Document> allDebts,
      bool send,
      bool generatePdf = true)
        {
            try
            {
                if (documents == null || !documents.Any())
                {
                    throw new Exception("No documents were provided for PDF generation.");
                }

                if (building == null)
                {
                    throw new Exception("Building is null.");
                }

                double total = 0;
                double owes = 0;
                double demands = 0;

                // ============================================================
                // CALCULATE BUILDING TOTALS
                // ============================================================

                try
                {
                    if (building.CustomerRefId != null &&
                        building.Customers != null &&
                        building.Customers.Any() &&
                        building.Customers.Count() <= 1)
                    {
                        total = (double)await _unitOfWork.Documents.Query()
                            .Where(x =>
                                x.CustomerId == building.CustomerRefId &&
                                x.PaymentStatus == PaymentStatus.Неплатено)
                            .SumAsync(x => x.TotalOutput);
                    }
                    else
                    {
                        var results = GetFilteredBookFinancials(
                            1201,
                            building.Id)
                            .ToList();

                        demands = results
                            .Where(x => !x.DontSum)
                            .Sum(x => x.Demands);

                        owes = results
                            .Where(x => !x.DontSum)
                            .Sum(x => x.Owes);

                        total = owes - demands;
                    }
                }
                catch (Exception ex)
                {
                    throw new Exception(
                        $"ERROR while calculating building totals. " +
                        $"BuildingId={building.Id}, BuildingName={building.Name}",
                        ex);
                }

                // ============================================================
                // CREATE FINAL PDF
                // ============================================================

                PdfDocument endDoc = null;

                try
                {
                    endDoc = new PdfDocument();

                    int documentIndex = 0;

                    foreach (var item in documents)
                    {
                        documentIndex++;

                        try
                        {
                            if (item == null)
                            {
                                throw new Exception(
                                    $"Document #{documentIndex} is null.");
                            }

                            // ====================================================
                            // MAP DOCUMENT
                            // ====================================================

                            var document =
                                App.FullMapper.Map<DocumentViewModel>(item);

                            if (document == null)
                            {
                                throw new Exception(
                                    $"Document mapping returned null. " +
                                    $"DocumentId={item.Id}");
                            }

                            document.TotalBuildingDemands = (int)demands;
                            document.TotalBuildingOwes = (int)owes;

                            // ====================================================
                            // GET CUSTOMER DEBTS
                            // ====================================================
                            var utcToday = DateOnly.FromDateTime(DateTime.UtcNow);

                            var customerDocs = await _unitOfWork.Documents.GetAllAsync(x => x.Where(c =>
                                c.CustomerId == document.CustomerId &&
                                c.DateReceived.HasValue &&
                                c.DateReceived.Value < utcToday
                            ));
                            var dataBookFinancial = await _unitOfWork.BookFinancials.GetAllAsync(x => x.Where(b => b.CustomerId == document.CustomerId && b.InvoiceId == (int)InvoiceTyp.Recieve));

                            var pobaruva = dataBookFinancial.Sum(x => x.Demands);

                            double dolzi = customerDocs
                                .Where(x => x.Date.HasValue && x.Date.Value > new DateOnly(2021, 1, 1))
                                .Sum(x => (double)(x.TotalOutput ?? 0));

                            if (dataBookFinancial.Any(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1)))
                            {
                                dolzi += dataBookFinancial
                                    .Where(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1))
                                    .Sum(x => x.Owes);
                            }

                            var saldo = pobaruva - dolzi;
                            if (dolzi > pobaruva)
                            {
                                document.Debt = saldo.ToString();
                            }
                            //                          var debtQuery = (
                            //    allDebts != null && allDebts.Any()
                            //        ? allDebts.Where(x =>
                            //            x.CustomerId == item.CustomerId &&
                            //            x.PaymentStatus != 0)
                            //        : _unitOfWork.Documents
                            //            .GetAll()
                            //            .Where(x =>
                            //                x.CustomerId == item.CustomerId &&
                            //                x.PaymentStatus != 0)
                            //).OrderBy(x => x.Id).ToList();

                            //                          // Последната сметка никогаш не се смета за заостанат долг
                            //                          var previousDebts = debtQuery
                            //                              .Take(Math.Max(0, debtQuery.Count - 1))
                            //                              .ToList();

                            //                          if (previousDebts.Any())
                            //                          {
                            //                              var allParts = previousDebts
                            //                                  .SelectMany(x =>
                            //                                      (
                            //                                          x.ToDocument ??
                            //                                          x.DateReceived?.ToString("yyyy-MM") ??
                            //                                          string.Empty
                            //                                      )
                            //                                      .Split(',', StringSplitOptions.RemoveEmptyEntries))
                            //                                  .ToList();

                            //                              var distinctParts = allParts
                            //                                  .Distinct()
                            //                                  .ToList();

                            //                              document.Debt =
                            //                                  string.Join(",", distinctParts) +
                            //                                  " : " +
                            //                                  previousDebts.Sum(x => x.TotalOutput ?? 0);
                            //                          }
                            //                          else
                            //                          {
                            //                              document.Debt = string.Empty;
                            //                          }
                            // ====================================================
                            // COMPANY
                            // ====================================================

                            document.Company =
                                App.FullMapper.Map<CompanyConfig>(
                                    _config.Value);

                            if (document.Company == null)
                            {
                                throw new Exception(
                                    $"Company configuration is null. " +
                                    $"DocumentId={item.Id}");
                            }

                            document.IsForPdf = true;

                            // ====================================================
                            // SEND EMAIL
                            // ====================================================
                            var sendToMail = send &&
                                !string.IsNullOrWhiteSpace(
                                    document.Customer?.Email);
                            if (sendToMail)
                            {
                                try
                                {
                                    await CreateAndSend(document);
                                }
                                catch (Exception mailEx)
                                {
                                    throw new Exception(
                                        $"ERROR while creating/sending PDF email. " +
                                        $"DocumentId={item.Id}, " +
                                        $"CustomerId={item.CustomerId}, " +
                                        $"Email={document.Customer.Email}",
                                        mailEx);
                                }
                            }

                            // ====================================================
                            // RENDER HTML
                            // ====================================================

                            string htmlContent;

                            try
                            {
                                htmlContent =
                                    await RenderPartialViewToStringAsync(
                                        "~/Views/Shared/_DocumentDetailPartialPrint.cshtml",
                                        document);
                            }
                            catch (Exception viewEx)
                            {
                                throw new Exception(
                                    $"ERROR rendering invoice HTML. " +
                                    $"DocumentId={item.Id}",
                                    viewEx);
                            }

                            if (string.IsNullOrWhiteSpace(htmlContent))
                            {
                                throw new Exception(
                                    $"Generated HTML is empty. " +
                                    $"DocumentId={item.Id}");
                            }

                            // ====================================================
                            // BASE URL
                            // ====================================================

                            var request =
                                _httpContextAccessor?.HttpContext?.Request;

                            string baseUrl =
                                request != null
                                    ? $"{request.Scheme}://{request.Host.Value}/"
                                    : null;
                            var isPayed = item.PaymentStatus == PaymentStatus.Платено;
                            // ====================================================
                            // CONVERT HTML -> PDF
                            // ====================================================
                            // generatePdf=false (збирна по група): само праќање, без PDF за печатење
                            if (generatePdf && (!sendToMail && !isPayed))
                            {
                                PdfDocument singleDoc = null;

                                try
                                {
                                    var converter = new HtmlToPdf();

                                    converter.Options.PdfPageSize = PdfPageSize.A4;
                                    converter.Options.PdfPageOrientation = PdfPageOrientation.Portrait;

                                    converter.Options.MarginTop = 5;
                                    converter.Options.MarginBottom = 5;
                                    converter.Options.MarginLeft = 5;
                                    converter.Options.MarginRight = 5;

                                    converter.Options.WebPageWidth = 794;
                                    converter.Options.WebPageHeight = 0;
                                    converter.Options.WebPageFixedSize = false;

                                    converter.Options.AutoFitWidth = HtmlToPdfPageFitMode.ShrinkOnly;
                                    converter.Options.AutoFitHeight = HtmlToPdfPageFitMode.NoAdjustment;
                                    htmlContent = PdfSpeed.Prepare(converter, htmlContent);
                                    singleDoc = string.IsNullOrWhiteSpace(baseUrl)
                                        ? converter.ConvertHtmlString(htmlContent)
                                        : converter.ConvertHtmlString(
                                            htmlContent,
                                            baseUrl);

                                    if (singleDoc == null)
                                    {
                                        throw new Exception(
                                            $"SelectPdf returned null PdfDocument. " +
                                            $"DocumentId={item.Id}");
                                    }

                                    if (singleDoc.Pages == null ||
                                        singleDoc.Pages.Count == 0)
                                    {
                                        throw new Exception(
                                            $"SelectPdf generated 0 pages. " +
                                            $"DocumentId={item.Id}");
                                    }

                                    // =================================================
                                    // IMPORTANT
                                    // Append entire document instead of AddPage()
                                    // =================================================

                                    if (true)
                                    {

                                    }
                                    endDoc.Append(singleDoc);

                                    singleDoc = null;
                                }
                                catch (Exception pdfEx)
                                {
                                    throw new Exception(
                                        $"ERROR converting HTML to PDF. " +
                                        $"DocumentId={item.Id}, " +
                                        $"DocumentNumber={item.Number}, " +
                                        $"HTML length={htmlContent.Length}, " +
                                        $"BaseUrl={baseUrl}",
                                        pdfEx);
                                }
                                finally
                                {
                                    try
                                    {
                                        singleDoc?.Close();
                                    }
                                    catch
                                    {
                                    }
                                }
                            }
                        }
                        catch (Exception documentEx)
                        {
                            throw new Exception(
                                $"ERROR processing document " +
                                $"{documentIndex}/{documents.Count}. " +
                                $"DocumentId={item?.Id}, " +
                                $"CustomerId={item?.CustomerId}, " +
                                $"Number={item?.Number}",
                                documentEx);
                        }
                    }

                    // ============================================================
                    // CHECK FINAL PDF
                    // ============================================================

                    if (!generatePdf)
                    {
                        return new OkResult();
                    }

                    if (endDoc == null)
                    {
                        throw new Exception(
                            "Final PdfDocument is null.");
                    }

                    if (endDoc.Pages == null ||
                        endDoc.Pages.Count == 0)
                    {
                        throw new Exception(
                            "Final PDF contains 0 pages.");
                    }

                    // ============================================================
                    // SAVE PDF
                    // ============================================================

                    try
                    {
                        using var pdfStream = new MemoryStream();

                        endDoc.Save(pdfStream);

                        if (pdfStream.Length == 0)
                        {
                            throw new Exception(
                                "PDF stream is empty after Save().");
                        }

                        byte[] pdfBytes =
                            pdfStream.ToArray();

                        var fileResult =
                            new FileContentResult(
                                pdfBytes,
                                "application/pdf");

                        var dateOnly =
                            documents.FirstOrDefault()?.Date;

                        if (dateOnly != null)
                        {
                            fileResult.FileDownloadName =
                                $"{building.Name}_" +
                                $"{dateOnly.Value.Month}_" +
                                $"{dateOnly.Value.Year}.pdf";
                        }
                        else
                        {
                            fileResult.FileDownloadName =
                                $"{building.Name}_Invoices.pdf";
                        }

                        return fileResult;
                    }
                    catch (Exception saveEx)
                    {
                        throw new Exception(
                            $"ERROR SAVING FINAL PDF. " +
                            $"BuildingId={building.Id}, " +
                            $"BuildingName={building.Name}, " +
                            $"Documents={documents.Count}, " +
                            $"Pages={endDoc.Pages?.Count ?? 0}",
                            saveEx);
                    }
                }
                finally
                {
                    try
                    {
                        endDoc?.Close();
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                return Content(
                    "========================================\n" +
                    "CLEANHUB PDF ERROR\n" +
                    "========================================\n\n" +
                    ex.ToString(),
                    "text/plain");
            }
        }
        private string RenderInvoiceHtml(Document doc, Building building, List<Document> customerDebts)
        {
            return $"<html><body><h1>Фактура бр. {doc.Number}</h1><p>За: {doc.Customer?.CustomerInfo}</p><p>Износ: {doc.TotalOutput} ден.</p></body></html>";
        }

        private async Task SendEmailWithPdfAsync(string emailTo, string htmlContent, int docNumber)
        {
            try
            {
                var converter = new HtmlToPdf();
                PdfDocument pdfDoc = converter.ConvertHtmlString(htmlContent);

                using var ms = new MemoryStream();
                pdfDoc.Save(ms);
                pdfDoc.Close();
                ms.Position = 0;

                using var mail = new MailMessage();
                mail.From = new MailAddress("your-email@domain.com", "CleanHub System");
                mail.To.Add(emailTo);
                mail.Subject = $"Фактура бр. {docNumber}";
                mail.Body = "Почитувани, во прилог е вашата најнова фактура.";
                mail.Attachments.Add(new Attachment(ms, $"Faktura_{docNumber}.pdf", "application/pdf"));

                using var smtp = new SmtpClient("smtp.yourserver.com", 587);
                smtp.Credentials = new NetworkCredential("your-email@domain.com", "your-password");
                smtp.EnableSsl = true;

                await smtp.SendMailAsync(mail);
            }
            catch
            {
            }
        }

        [HttpGet]
        public async Task<IActionResult> Create(int? id, int? buildingId, DateTime? date)
        {
            try
            {
                var documentViewModel = new DocumentViewModel();
                ViewBag.RouteId = id;
                var now = DateTime.UtcNow;

                if (!date.HasValue)
                {
                    var lastDayOfLastMonth = new DateTime(now.Year, now.Month, 1).AddDays(-1);
                    documentViewModel.Date = DateOnly.FromDateTime(lastDayOfLastMonth);
                }
                else
                {
                    documentViewModel.Date = DateOnly.FromDateTime(date.Value);
                }

                documentViewModel.Company = _config.Value;
                var buildings = new List<Building>();

                if (id == 2)
                {
                    buildings = (List<Building>)await _unitOfWork.Buildings
                            .GetAllAsync(query => query.Select(b => new Building()
                            {
                                Id = b.Id,
                                Name = b.Name
                            }));

                    documentViewModel.Buildings = App.FullMapper.Map<List<BuildingViewModel>>(buildings);
                    documentViewModel.Building = buildingId.HasValue
                            ? documentViewModel.Buildings.FirstOrDefault(x => x.Id == buildingId.Value)
                            : documentViewModel.Buildings.FirstOrDefault();

                    if (documentViewModel.Building == null)
                    {
                        documentViewModel.Building = documentViewModel.Buildings.FirstOrDefault();
                    }

                    documentViewModel.BuildingId = documentViewModel.Building?.Id ?? 0;
                    documentViewModel.Building.BuildingProducts = new List<BuildingProductViewModel>();
                }
                else
                {
                    buildings = (List<Building>)await _unitOfWork.Buildings
                            .GetAllAsync(query => query
                                    .Include(x => x.BuildingProducts)
                                    .Include(x => x.Customers)
                                    .Select(b => new Building()
                                    {
                                        Id = b.Id,
                                        Name = b.Name,
                                        ReserveFund = b.ReserveFund,
                                        Customers = b.Customers,
                                        BuildingProducts = b.BuildingProducts
                                    }));

                    documentViewModel.Buildings = App.FullMapper.Map<List<BuildingViewModel>>(buildings);
                    documentViewModel.Building = buildingId.HasValue
                            ? documentViewModel.Buildings.FirstOrDefault(x => x.Id == buildingId.Value)
                            : documentViewModel.Buildings.FirstOrDefault();

                    if (documentViewModel.Building == null)
                    {
                        documentViewModel.Building = documentViewModel.Buildings.FirstOrDefault();
                    }

                    if (documentViewModel.Building == null)
                    {
                        throw new Exception($"Building not found. BuildingId = {buildingId}, Id = {id}");
                    }

                    documentViewModel.BuildingId = documentViewModel.Building.Id;
                    documentViewModel.Building.Customers = documentViewModel.Building.Customers
                            .Where(x => !x.Hide && x.Inactive != true && x.ActiveDatum.HasValue && x.ActiveDatum <= documentViewModel.Date)
                            .ToList();

                    var filteredProducts = (id == 0)
                            ? documentViewModel.Building.BuildingProducts
                            : documentViewModel.Building.BuildingProducts
                                .Where(x => x.ArticleNotes != null && x.ArticleNotes.ToLower().Contains("влез"))
                                .ToList();

                    if (filteredProducts != null && filteredProducts.Any())
                    {
                        documentViewModel.Building.BuildingProducts = filteredProducts;
                    }
                    else
                    {
                        var basicProducts = (id == 0)
                                ? await _unitOfWork.Products.GetAllAsync()
                                : await _unitOfWork.Products.GetAllAsync(x => x.Where(p => p.ArticleNotes != null && p.ArticleNotes.Contains("влез")));

                        documentViewModel.Building.BuildingProducts = App.FullMapper.Map<List<BuildingProductViewModel>>(basicProducts);

                        foreach (var product in documentViewModel.Building.BuildingProducts.Where(p => p.ArticleNotes != null && p.ArticleNotes.ToLower().Contains("резервен")))
                        {
                            if (documentViewModel.Building.ReserveFund != null)
                            {
                                product.Price = documentViewModel.Building.ReserveFund.Value;
                            }
                        }
                    }
                }

                if (documentViewModel.Building?.BuildingProducts == null)
                {
                    documentViewModel.Building.BuildingProducts = new List<BuildingProductViewModel>();
                }

                foreach (var product in documentViewModel.Building.BuildingProducts)
                {
                    if (product.PriceWithTax == null) product.PriceWithTax = 0;
                    if (product.Total == null) product.Total = 0;
                }

                ViewBag.Buildings = new SelectList(buildings, "Id", "Name", documentViewModel.BuildingId);
                ViewBag.SelectedBuildingName = documentViewModel.Building?.Name;
                ViewBag.BuildingId = documentViewModel.BuildingId;

                var results = GetFilteredBookFinancials(1201, documentViewModel.BuildingId.Value).ToList();

                documentViewModel.TotalBuildingDemands = results.Where(x => !x.DontSum).Sum(x => x.Demands);
                documentViewModel.TotalBuildingOwes = results.Where(x => !x.DontSum).Sum(x => x.Owes);

                return View(documentViewModel);
            }
            catch (Exception ex)
            {
                return Content(
                    "========================================\n" +
                    "CLEANHUB GET CREATE ERROR\n" +
                    "========================================\n\n" +
                    ex.ToString(),
                    "text/plain");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateCostForBuilding(DocumentViewModel document, string actionType)
        {
            bool send = actionType == "send";
            ModelState.Remove(nameof(actionType));
            if (ModelState.IsValid)
            {
                var building = await _unitOfWork.Buildings.GetByIdAsync(x => x.Id == document.BuildingId);
                var toDocument = DocumentService.GetMonthAsString(document.Date.Value.Month) + " " + document.Date.Value.Year;

                if (document.BuildingId == null || document.BuildingId == 0)
                {
                    document.BuildingId = 1;
                }

                ViewBag.Buildings = new SelectList(Buildings, "Id", "Name", document.BuildingId);

                var selectedBuildingName = Buildings?.FirstOrDefault(x => x.Id == building.Id)?.Name;
                if (selectedBuildingName != null)
                    ViewBag.SelectedBuildingName = selectedBuildingName;

                foreach (var product in document.Building.BuildingProducts.Where(x => !string.IsNullOrEmpty(x.ArticleNotes)))
                {
                    var bookFinancial = new BookFinancialViewModel
                    {
                        DatumF = document.Date,
                        InvoiceId = 1201, // Заменет Constants.Reserve
                        Demands = 0,
                        Owes = PriceHelper.CalculatePriceWithTax(product.Price, product.Tax),
                        CustomerId = building.CustomerRefId ?? building.Id,
                        DocumentTypId = 5,
                        Description = product.ArticleNotes,
                        Status = PaymentStatus.Неплатено
                    };
                    _unitOfWork.BookFinancials.Add(App.FullMapper.Map<BookFinancial>(bookFinancial));
                }
                await _unitOfWork.SaveChangesAsync();
            }

            return View(document);
        }

        [HttpPost]
        public async Task<IActionResult> CreateBookFinancial(PaymentType PaymentType, DateTime PaymentDate, string PaymentNumber, string PaymentDescription, int Total, int customerId)
        {
            if (PaymentType == PaymentType.Owes)
            {
                var bookFinancialMinus = new BookFinancial()
                {
                    CustomerId = customerId,
                    Description = PaymentDescription,
                    Demands = 0,
                    Owes = Total,
                    PaymentType = PaymentType,
                    PaymentDate = DateOnly.FromDateTime(PaymentDate),
                    InvoiceId = (int)InvoiceTyp.Recieve,
                    DocumentTypId = 4,
                    Status = PaymentStatus.Неплатено,
                    Time = DateTime.UtcNow,
                    DatumF = DateOnly.FromDateTime(PaymentDate),
                    DateTimeChanges = DateTime.UtcNow
                };
                _unitOfWork.BookFinancials.Add(bookFinancialMinus);

                await _unitOfWork.SaveChangesAsync();

                return Ok(new { success = true, message = "Успешно зачувано книжење!" });
            }
            else if (PaymentType == PaymentType.Subscription)
            {
                var customer = customerId != 0 ? await _unitOfWork.Customers.GetByIdAsync(x => x.Id == customerId) : null;
                if (customer != null)
                {
                    var utcToday = DateOnly.FromDateTime(DateTime.UtcNow);

                    var customerDocs = await _unitOfWork.Documents.GetAllAsync(x => x.Where(c =>
                        c.CustomerId == customerId &&
                        c.DateReceived.HasValue &&
                        c.DateReceived.Value < utcToday
                    ));
                    var dataBookFinancial = await _unitOfWork.BookFinancials.GetAllAsync(x => x.Where(b => b.CustomerId == customerId && b.InvoiceId == (int)InvoiceTyp.Recieve));

                    var pobaruva = dataBookFinancial.Sum(x => x.Demands);

                    double dolzi = customerDocs
                        .Where(x => x.Date.HasValue && x.Date.Value > new DateOnly(2021, 1, 1))
                        .Sum(x => (double)(x.TotalOutput ?? 0));

                    if (dataBookFinancial.Any(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1)))
                    {
                        dolzi += dataBookFinancial
                            .Where(x => x.Owes != 0 && x.DatumF.HasValue && x.DatumF.Value >= new DateOnly(2021, 1, 1))
                            .Sum(x => x.Owes);
                    }

                    var saldo = pobaruva - dolzi;
                    if (saldo < 0)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = "Салдото е помало од 0. Не може да се додаде претплата. Ве молиме платете или порамнете ги неплатените фактури за салдото да биде 0, а потоа обидете се повторно."
                        });
                    }
                    else
                    {
                        if (customer.Subscription == null)
                        {
                            customer.Subscription = Total;
                        }
                        else
                        {
                            customer.Subscription += Total;
                        }
                        customer.SubscriptionDescription += string.IsNullOrWhiteSpace(customer.SubscriptionDescription) ? PaymentDescription : "," + Environment.NewLine + PaymentDescription;

                        _unitOfWork.Customers.Update(customer);
                    }
                }
            }
            var bookFinancial = new BookFinancial()
            {
                CustomerId = customerId,
                Description = PaymentDescription,
                Demands = Total,
                Owes = 0,
                PaymentType = PaymentType,
                PaymentDate = DateOnly.FromDateTime(PaymentDate),
                InvoiceId = (int)InvoiceTyp.Recieve,
                DocumentTypId = 4,
                Status = (int)PaymentStatus.Платено,
                Time = DateTime.UtcNow,
                DatumF = DateOnly.FromDateTime(PaymentDate),
                DateTimeChanges = DateTime.UtcNow
            };
            _unitOfWork.BookFinancials.Add(bookFinancial);


            await _unitOfWork.SaveChangesAsync();

            return Ok(new { success = true, message = "Успешно зачувано плаќање!" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePaymentMultipleDocuments(string SelectedInvoiceIds, PaymentType PaymentType, DateTime PaymentDate, string PaymentNumber, string PaymentDescription, int Total)
        {
            if (SelectedInvoiceIds == null || !SelectedInvoiceIds.Any())
            {
                TempData["Error"] = "Изберете најмалку една фактура.";
                return RedirectToAction(nameof(Index));
            }
            var ids = SelectedInvoiceIds.Split(',').Select(int.Parse).ToList();

            var documents = await _unitOfWork.Documents
                .Query()
                .Include(x => x.Books)
                .Where(x => ids.Contains(x.Id))
                .ToListAsync();

            if (documents != null && documents.Any())
            {
                foreach (var document in documents)
                {
                    var bookFinancials = _unitOfWork.BookFinancials.GetAll(q => q.Where(x => x.DocumentId == document.Id)).ToList();

                    if (PaymentDate != DateTime.MinValue)
                    {
                        document.PaymentDate = DateOnly.FromDateTime(PaymentDate);
                    }
                    if (PaymentType != PaymentType.Bank)
                    {
                        document.PaymentType = PaymentType;
                    }
                    if (!string.IsNullOrEmpty(PaymentNumber))
                    {
                        document.PaymentNumber = PaymentNumber;
                    }
                    if (!string.IsNullOrEmpty(PaymentDescription))
                    {
                        document.PaymentDescription = PaymentDescription;
                    }
                    if (Total != 0)
                    {
                        document.TotalOutput = Total;
                    }
                    _unitOfWork.Documents.Update(document);
                    if (bookFinancials != null && bookFinancials.Any())
                    {
                        foreach (var bookFinancial in bookFinancials)
                        {
                            if (!string.IsNullOrEmpty(PaymentNumber))
                            {
                                bookFinancial.PaymentNumber = PaymentNumber;
                            }
                            if (!string.IsNullOrEmpty(PaymentDescription))
                            {
                                bookFinancial.Description = PaymentDescription;
                            }
                            if (Total != 0 && bookFinancial.InvoiceId == 1200)
                            {
                                bookFinancial.Demands = Total;
                            }
                            bookFinancial.DateTimeChanges = DateTime.UtcNow;
                        }
                    }
                    var docCustomerId = document.CustomerId.Value;
                    bookFinancials = _unitOfWork.BookFinancials.GetAll(q => q.Where(x => x.CustomerId == docCustomerId && x.InvoiceId == 1200)).ToList();
                    var existsInBookFinancials = AlreadyPayedInBookFinancials(bookFinancials, document.CustomerId.Value, document.ToDocument);

                    if (existsInBookFinancials)
                    {
                        var bookFinancial = FindPaidBookFinancial(bookFinancials, document.CustomerId.Value, document.ToDocument);

                        if (!string.IsNullOrEmpty(PaymentNumber))
                        {
                            bookFinancial.PaymentNumber = PaymentNumber;
                        }
                        if (!string.IsNullOrEmpty(PaymentDescription))
                        {
                            bookFinancial.Description = PaymentDescription;
                        }
                        if (Total != 0 && bookFinancial.InvoiceId == 1200)
                        {
                            bookFinancial.Demands = Total;
                        }
                        bookFinancial.DateTimeChanges = DateTime.UtcNow;
                    }
                    else
                    {
                        CreateBookFinancialAndReserve(document, document.CustomerId.Value, 0, document.PaymentDate, document.PaymentType, document.PaymentNumber, false);
                    }
                }

                await _unitOfWork.SaveChangesAsync();
                var customerId = documents?.FirstOrDefault()?.CustomerId;
                var customer = await _unitOfWork.Customers.GetByIdAsync(x => x.Id == customerId, inc => inc.Include(bu => bu.Building));
                var building = customer?.Building;
                if (building != null)
                {
                    TempData["SelectedBuildingId"] = building.Id;
                    TempData["SelectedBuildingName"] = building.Name;
                }
            }

            TempData["Success"] = $"{ids.Count} фактури се успешно изменети.";

            return RedirectToAction(nameof(Index), new { fromPaymentStatus = true });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteMultipleDocuments(string SelectedInvoiceIds)
        {
            if (SelectedInvoiceIds == null || !SelectedInvoiceIds.Any())
            {
                TempData["Error"] = "Изберете најмалку една фактура.";
                return RedirectToAction(nameof(Index));
            }
            var ids = SelectedInvoiceIds.Split(',').Select(int.Parse).ToList();

            var booksToDelete = _unitOfWork.Books.GetAll(q => q.Where(x => ids.Contains(x.DocId))).ToList();
            if (booksToDelete != null && booksToDelete.Any())
            {
                _unitOfWork.Books.DeleteRange(booksToDelete);
            }
            var bookFinancialsToDelete = _unitOfWork.BookFinancials.GetAll(q => q.Where(x => x.DocumentId.HasValue && ids.Contains(x.DocumentId.Value))).ToList();
            if (bookFinancialsToDelete != null && bookFinancialsToDelete.Any())
            {
                _unitOfWork.BookFinancials.DeleteRange(bookFinancialsToDelete);
            }

            var documentsToDelete = _unitOfWork.Documents.GetAll(q => q.Where(x => ids.Contains(x.Id))).ToList();
            if (documentsToDelete != null && documentsToDelete.Any())
            {
                foreach (var docu in documentsToDelete)
                {
                    if (docu.PaymentStatus == (int)PaymentStatus.Платено)
                    {
                        var customer = await _unitOfWork.Customers.GetByIdAsync(x => x.Id == docu.CustomerId, inc => inc.Include(bu => bu.Building));
                        if (customer != null)
                        {
                            if (customer.Subscription == null)
                            {
                                customer.Subscription = (int)docu.TotalOutput.Value;
                            }
                            if (customer.Subscription.HasValue)
                            {
                                customer.Subscription += (int)docu.TotalOutput.Value;
                            }
                            _unitOfWork.Customers.Update(customer);
                        }
                    }
                }
                _unitOfWork.Documents.DeleteRange(documentsToDelete);
                await _unitOfWork.SaveChangesAsync();
                var idsDoc = documentsToDelete.Select(d => d.Id.ToString()).ToList();

                var documents = _context.DokumentiTest.Where(x => idsDoc.Contains(x.Dokid));
                if (documents != null && documents.Any())
                {
                    _context.DokumentiTest.RemoveRange(documents);
                    _context.SaveChanges();
                }
                var customerId = documentsToDelete?.FirstOrDefault()?.CustomerId;
                var customerFirst = await _unitOfWork.Customers.GetByIdAsync(x => x.Id == customerId, inc => inc.Include(bu => bu.Building));

                var building = customerFirst?.Building;
                if (building != null)
                {
                    TempData["SelectedBuildingId"] = building.Id;
                    TempData["SelectedBuildingName"] = building.Name;
                }
            }

            TempData["Success"] = $"{ids.Count} фактури се успешно избришани.";

            return RedirectToAction(nameof(Index), new { fromPaymentStatus = true });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetMultiplePayments(
    string SelectedInvoiceIds,
    PaymentType PaymentType,
    DateTime PaymentDate,
    string PaymentNumber,
    string PaymentDescription)
        {
            if (string.IsNullOrWhiteSpace(SelectedInvoiceIds))
            {
                TempData["Error"] = "Изберете најмалку една фактура.";
                return RedirectToAction("Index");
            }

            var ids = SelectedInvoiceIds
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(int.Parse)
                .Distinct()
                .ToList();

            var documents = _unitOfWork.Documents
                .GetAll(query => query
                    .Where(d => ids.Contains(d.Id))
                    .Include(d => d.Customer)
                    .ThenInclude(c => c.BookFinancials))
                .ToList();

            if (documents == null || !documents.Any())
            {
                TempData["Error"] = "Не се пронајдени фактурите.";
                return RedirectToAction("Index");
            }

            // Само фактури кои сè уште НЕ се платени
            var unpaidDocuments = documents
                .Where(d => d.PaymentStatus != PaymentStatus.Платено)
                .ToList();

            // Ако сите веќе се платени, вториот клик нема да направи ништо
            if (!unpaidDocuments.Any())
            {
                TempData["Error"] = "Избраните фактури веќе се платени.";
                return RedirectToAction(nameof(Index), new { fromPaymentStatus = true });
            }

            foreach (var document in unpaidDocuments)
            {
                document.PaymentStatus = PaymentStatus.Платено;
                document.PaymentDate = DateOnly.FromDateTime(PaymentDate);
                document.PaymentDescription = PaymentDescription;
                document.PaymentType = PaymentType;
                document.PaymentNumber = PaymentNumber;

                SetStatusPayment(
                    App.FullMapper.Map<DocumentViewModel>(document)
                );
            }

            await _unitOfWork.SaveChangesAsync();

            var customerId = unpaidDocuments.FirstOrDefault()?.CustomerId;

            var customer = await _unitOfWork.Customers.GetByIdAsync(
                x => x.Id == customerId,
                inc => inc.Include(bu => bu.Building)
            );

            var building = customer?.Building;

            if (building != null)
            {
                TempData["SelectedBuildingId"] = building.Id;
                TempData["SelectedBuildingName"] = building.Name;
            }

            TempData["Success"] =
                $"{unpaidDocuments.Count} фактури се успешно платени.";

            return RedirectToAction(nameof(Index), new { fromPaymentStatus = true });
        }

        private void CreateSpecialInvoice(DocumentViewModel document)
        {
            int sum = 0;
            var energyValues = document.Building?.BuildingProducts
                .Where(x => x.ArticleNotes != null && x.Total != 0 && (x.ArticleNotes.ToLower().Contains("енер.") || x.ArticleNotes.ToLower().Contains("осветлување")))
                .ToList();

            if (energyValues != null && energyValues.Any())
            {
                sum = (int)Math.Round((decimal)energyValues.Sum(x => x.Total), MidpointRounding.AwayFromZero);
            }
            if (sum == 0)
            {
                return;
            }

            var specialInvoiceViewModel = new SpecialInvoiceViewModel
            {
                ForDate = document.Date ?? DateOnly.MinValue.AddMonths(-1),
                Total = sum,
                InvoiceId = Constants.Energy,
                BuildingId = document.BuildingId,
                Status = PaymentStatus.Неплатено
            };
            specialInvoiceViewModel.Building = null;
            var specialInvoice = App.FullMapper.Map<SpecialInvoice>(specialInvoiceViewModel);
            _unitOfWork.SpecialInvoices.UpdateSpecialInvoices(document, specialInvoice);
        }

        private void CreateBookFinancialAndReserve(Document docEntity, int customerId, int reserve, DateOnly? paymentDate, PaymentType? paymentType, string? paymentNumber, bool fromSubscription)
        {
            if (docEntity.PaymentStatus == PaymentStatus.Платено)
            {
                var bookFinancials = _unitOfWork.BookFinancials.GetAll(q => q.Where(x => x.CustomerId == customerId)).ToList();
                var existsInBookFinancials = AlreadyPayedInBookFinancials(bookFinancials, customerId, docEntity.ToDocument);
                if (!existsInBookFinancials && fromSubscription)
                {
                    var bookFinancialViewModel = new BookFinancialViewModel
                    {
                        InvoiceId = Constants.Recieve,
                        DocumentId = docEntity.Id,
                        Demands = docEntity!.TotalOutput!.Value!,
                        Owes = 0,
                        DocumentTypId = 4,
                        CustomerId = customerId,
                        Time = DateTime.Now,
                        Status = PaymentStatus.Платено,
                        DatumF = docEntity.DateReceived,
                        PaymentDate = paymentDate.HasValue && paymentDate.Value != DateOnly.MinValue ? paymentDate.Value : DateOnly.FromDateTime(DateTime.UtcNow),
                        PaymentType = docEntity.PaymentType.Value,
                        Description = "Платено од претплата за " + docEntity.ToDocument,
                        PaymentNumber = paymentNumber
                    };
                    CreateReserve(docEntity, customerId, reserve, paymentDate, paymentType, paymentNumber, fromSubscription);
                    var bookFinancial = App.FullMapper.Map<BookFinancial>(bookFinancialViewModel);
                    _unitOfWork.BookFinancials.Add(bookFinancial);
                }
                else if (!existsInBookFinancials)
                {
                    var bookFinancialViewModel = new BookFinancialViewModel
                    {
                        InvoiceId = Constants.Recieve,
                        DocumentId = docEntity.Id,
                        Demands = docEntity!.TotalOutput!.Value!,
                        Owes = 0,
                        DocumentTypId = 4,
                        CustomerId = customerId,
                        Time = DateTime.Now,
                        Status = PaymentStatus.Платено,
                        DatumF = docEntity.DateReceived,
                        PaymentDate = paymentDate.HasValue && paymentDate.Value != DateOnly.MinValue ? paymentDate.Value : DateOnly.FromDateTime(DateTime.UtcNow),
                        PaymentType = docEntity.PaymentType.Value,
                        Description = string.IsNullOrEmpty(docEntity.PaymentDescription) ? docEntity.PaymentType.GetEnumDescription() : docEntity.PaymentDescription,
                        PaymentNumber = paymentNumber
                    };
                    CreateReserve(docEntity, customerId, reserve, paymentDate, paymentType, paymentNumber, fromSubscription);
                    var bookFinancial = App.FullMapper.Map<BookFinancial>(bookFinancialViewModel);
                    _unitOfWork.BookFinancials.Add(bookFinancial);
                }
            }
        }

        public void CreateReserve(Document docEntity, int customerId, int reserve, DateOnly? paymentDate, PaymentType? paymentType, string? paymentNumber, bool fromSubscription)
        {
            var bookFinancialViewModelReserve = new BookFinancialViewModel();
            if (docEntity.PaymentStatus == PaymentStatus.Платено && fromSubscription)
            {
                bookFinancialViewModelReserve = new BookFinancialViewModel()
                {
                    InvoiceId = 1201, // Заменет Constants.Reserve со 1201
                    DocumentId = docEntity.Id,
                    Demands = docEntity.Books.FirstOrDefault(x => x.ArticleNotes.Contains("Резервен фонд"))?.Total ?? 0.0,
                    DocumentTypId = 4,
                    Owes = 0,
                    DatumF = docEntity.DateReceived,
                    CustomerId = customerId,
                    Status = docEntity.PaymentStatus,
                    Time = DateTime.Now,
                    Description = "Платено од претплата за " + docEntity.ToDocument,
                    PaymentDate = paymentDate.HasValue && paymentDate.Value != DateOnly.MinValue ? paymentDate.Value : DateOnly.FromDateTime(DateTime.UtcNow),
                    PaymentType = docEntity.PaymentType.Value,
                    PaymentNumber = paymentNumber
                };
            }
            else if (docEntity.PaymentStatus == PaymentStatus.Платено)
            {
                bookFinancialViewModelReserve = new BookFinancialViewModel()
                {
                    InvoiceId = 1201, // Заменет Constants.Reserve со 1201
                    DocumentId = docEntity.Id,
                    Demands = docEntity.Books.FirstOrDefault(x => x.ArticleNotes.Contains("Резервен фонд"))?.Total ?? 0.0,
                    DocumentTypId = 4,
                    Owes = 0,
                    DatumF = docEntity.DateReceived,
                    CustomerId = customerId,
                    Status = docEntity.PaymentStatus,
                    Time = DateTime.Now,
                    Description = string.IsNullOrEmpty(docEntity.PaymentDescription) ? docEntity.PaymentType.GetEnumDescription() : docEntity.PaymentDescription,
                    PaymentDate = paymentDate.HasValue && paymentDate.Value != DateOnly.MinValue ? paymentDate.Value : DateOnly.FromDateTime(DateTime.UtcNow),
                    PaymentType = docEntity.PaymentType.Value,
                    PaymentNumber = paymentNumber
                };
            }
            else
            {
                bookFinancialViewModelReserve = new BookFinancialViewModel()
                {
                    InvoiceId = 1201, // Заменет Constants.Reserve со 1201
                    DocumentId = docEntity.Id,
                    Demands = 0,
                    DocumentTypId = 4,
                    Owes = docEntity.Books.FirstOrDefault(x => x.ArticleNotes.Contains("Резервен фонд"))?.Total ?? 0.0,
                    DatumF = docEntity.DateReceived,
                    CustomerId = customerId,
                    Status = PaymentStatus.Неплатено,
                    Time = DateTime.Now,
                    Description = string.Empty,
                };
            }

            var bookFinancialReserve = App.FullMapper.Map<BookFinancial>(bookFinancialViewModelReserve);
            _unitOfWork.BookFinancials.Add(bookFinancialReserve);
        }

        private async Task<Document> CreateCustomerDocument(Customer customer, DocumentViewModel document, Building building)
        {
            var documentCustomer = new DocumentViewModel
            {
                CustomerId = customer.Id,
                Number = (await _unitOfWork.Documents.GetMaxAsync(x => x.Number) ?? 0) + 1,
                Date = document.Date
            };

            if (document.Date != null)
                documentCustomer.ToDocument = DocumentService.GetMonthAsString(document.Date.Value.Month) + " " + document.Date.Value.Year;

            documentCustomer.Description = building.Name;
            documentCustomer.Date = document.Date;
            documentCustomer.CreatedTime = DateTime.UtcNow;

            if (document.Date != null)
                documentCustomer.DateReceived = DateOnly.FromDateTime(document.Date.Value.ToDateTime(TimeOnly.MinValue).AddDays(10));

            documentCustomer.TotalInput = 0;
            var calculator = new PriceCalculator(building.Customers.ToList());
            var tempBuildingProducts = document.Building?.BuildingProducts.ToList();

            var hasSetCost = building.Customers?.Any(x => x.SetCost) == true;

            if (!customer.Garage)
            {
                tempBuildingProducts = tempBuildingProducts?
                    .Where(x => x.ArticleNotes == null || !x.ArticleNotes.Contains("гаража"))
                    .ToList();
            }

            if (hasSetCost && !customer.SetCost)
            {
                tempBuildingProducts = tempBuildingProducts?
                    .Where(x => !x.IsNew)
                    .ToList();
            }

            if (!customer.PresmetajAdministrativniTrosoci)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("административни трошоци", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajKomunalnaTaksaJavnoOsvetluvanje)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("комунална такса за јавно осветлување", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajOdrzuvanjeLift)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("одржување на лифт", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajOdrzuvanjeSmetki)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("одржување на сметки", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajPotrosenaElektricnaEnergija)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("потрошена електрична енергија", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajRezervenFond)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("резервен фонд", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajUpravitel)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("управител", StringComparison.OrdinalIgnoreCase));
            }

            if (!customer.PresmetajCistenjeVlez)
            {
                tempBuildingProducts?.RemoveAll(x => x.ArticleNotes != null && x.ArticleNotes.Contains("чистење на влез", StringComparison.OrdinalIgnoreCase));
            }

            calculator.CalculatePrices(tempBuildingProducts, customer);

            if (tempBuildingProducts != null)
            {
                float totalPriceWithTax = calculator.CalculateTotalPriceWithTaxSum(tempBuildingProducts);
                documentCustomer.TotalOutput = totalPriceWithTax;
            }

            var docEntity = App.FullMapper.Map<Document>(documentCustomer);
            _unitOfWork.Documents.Add(docEntity);
            await _unitOfWork.SaveChangesAsync();

            if (customer.Subscription.HasValue && customer.Subscription != 0 && customer.Subscription >= documentCustomer.TotalOutput)
            {
                customer.Subscription = (int?)(customer.Subscription - documentCustomer.TotalOutput.Value);
                docEntity.PaymentStatus = PaymentStatus.Платено;
                docEntity.PaymentType = PaymentType.Subscription;
                docEntity.Description = customer.Building.Name;
                docEntity.PaymentDate = DateOnly.FromDateTime(DateTime.UtcNow);

                _unitOfWork.Customers.Update(customer);
            }
            else
            {
                docEntity.PaymentStatus = PaymentStatus.Неплатено;
            }

            _unitOfWork.Documents.Update(docEntity);

            return docEntity;
        }

        private bool AlreadyPayedInBookFinancials(List<BookFinancial> bookFinancials, int customerId, string toDocument)
        {
            var months = new Dictionary<string, int>
            {
                { "Јануари", 1 }, { "Февруари", 2 }, { "Март", 3 }, { "Април", 4 },
                { "Мај", 5 }, { "Јуни", 6 }, { "Јули", 7 }, { "Август", 8 },
                { "Септември", 9 }, { "Октомври", 10 }, { "Ноември", 11 }, { "Декември", 12 }
            };

            if (string.IsNullOrEmpty(toDocument)) return false;

            var parts = toDocument.Split(' ');
            if (parts.Length < 2) return false;

            if (!months.TryGetValue(parts[0], out int month)) return false;
            if (!int.TryParse(parts[1], out int year)) return false;

            string yearText = year.ToString();

            var entries = bookFinancials
                .Where(x => x.CustomerId == customerId && !string.IsNullOrWhiteSpace(x.Description) && x.Description.Contains(yearText))
                .ToList();

            foreach (var bf in entries)
            {
                var desc = bf.Description.Trim();

                var range = Regex.Match(desc, @"(\d{1,2})\s*-\s*(\d{1,2})\s*/\s*" + yearText);
                if (range.Success)
                {
                    if (int.TryParse(range.Groups[1].Value, out int from) && int.TryParse(range.Groups[2].Value, out int to))
                    {
                        if (month >= from && month <= to) return true;
                    }
                }

                var list = Regex.Match(desc, @"([\d,\s]+)\s*/\s*" + yearText);
                if (list.Success)
                {
                    var foundMonths = list.Groups[1].Value.Split(',')
                        .Select(x => int.TryParse(x.Trim(), out int m) ? m : -1)
                        .Where(x => x > 0)
                        .ToList();

                    if (foundMonths.Contains(month)) return true;
                }

                var single = Regex.Match(desc, @"(\d{1,2})\s*/\s*" + yearText);
                if (single.Success)
                {
                    if (int.TryParse(single.Groups[1].Value, out int singleMonth) && singleMonth == month)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        private BookFinancial? FindPaidBookFinancial(
    List<BookFinancial> bookFinancials,
    int customerId,
    string toDocument)
        {
            var months = new Dictionary<string, int>
    {
        { "Јануари", 1 }, { "Февруари", 2 }, { "Март", 3 }, { "Април", 4 },
        { "Мај", 5 }, { "Јуни", 6 }, { "Јули", 7 }, { "Август", 8 },
        { "Септември", 9 }, { "Октомври", 10 }, { "Ноември", 11 }, { "Декември", 12 }
    };

            if (string.IsNullOrWhiteSpace(toDocument))
                return null;

            var parts = toDocument.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 2)
                return null;

            if (!months.TryGetValue(parts[0], out int month))
                return null;

            if (!int.TryParse(parts[1], out int year))
                return null;

            string yearText = year.ToString();

            var entries = bookFinancials
                .Where(x =>
                    x.CustomerId == customerId &&
                    !string.IsNullOrWhiteSpace(x.Description) &&
                    x.Description.Contains(yearText))
                .ToList();

            foreach (var bf in entries)
            {
                var desc = bf.Description!.Trim();

                // Beispiel: 1-3 / 2026
                var range = Regex.Match(
                    desc,
                    @"(\d{1,2})\s*-\s*(\d{1,2})\s*/\s*" + yearText);

                if (range.Success)
                {
                    if (int.TryParse(range.Groups[1].Value, out int from) &&
                        int.TryParse(range.Groups[2].Value, out int to))
                    {
                        if (month >= from && month <= to)
                            return bf;
                    }
                }

                // Beispiel: 1, 3, 5 / 2026
                var list = Regex.Match(
                    desc,
                    @"([\d,\s]+)\s*/\s*" + yearText);

                if (list.Success)
                {
                    var foundMonths = list.Groups[1].Value
                        .Split(',')
                        .Select(x => int.TryParse(x.Trim(), out int m) ? m : -1)
                        .Where(x => x > 0)
                        .ToList();

                    if (foundMonths.Contains(month))
                        return bf;
                }

                // Beispiel: 5 / 2026
                var single = Regex.Match(
                    desc,
                    @"(\d{1,2})\s*/\s*" + yearText);

                if (single.Success)
                {
                    if (int.TryParse(single.Groups[1].Value, out int singleMonth) &&
                        singleMonth == month)
                    {
                        return bf;
                    }
                }
            }

            return null;
        }
        public void SetStatusPayment(DocumentViewModel model)
        {
            var bookfinancialToUpdate = _unitOfWork.BookFinancials.GetAll(wh => wh.Where(x => x.DocumentId == model.Id));
            try
            {
                var documentToUpdate = _unitOfWork.Documents.GetByIdAsync(x => x.Id == model.Id, include: inc => inc.Include(bu => bu.Books).Include(cu => cu.Customer).ThenInclude(bu => bu.Building)).Result;

                documentToUpdate.PaymentStatus = PaymentStatus.Платено;
                documentToUpdate.PaymentDate = model.PaymentDate;
                documentToUpdate.PaymentDescription = model.PaymentDescription;
                documentToUpdate.PaymentType = model.PaymentType;
                documentToUpdate.PaymentNumber = model.PaymentNumber;

                if (bookfinancialToUpdate != null && bookfinancialToUpdate.Any())
                {
                    foreach (var item in bookfinancialToUpdate)
                    {
                        if (model.PaymentDate != null) item.PaymentDate = model.PaymentDate.Value;
                        item.PaymentType = model.PaymentType;
                        item.PaymentNumber = model.PaymentNumber;
                        item.Description = model.PaymentDescription;
                        item.Demands = item.Owes;
                        item.PaymentDate = model.PaymentDate;
                        item.DateTimeChanges = DateTime.UtcNow;
                        item.Owes = 0;
                        item.Status = PaymentStatus.Платено;
                    }
                    _unitOfWork.BookFinancials.UpdateRange(bookfinancialToUpdate);
                }
                else
                {
                    var listToAdd = new List<BookFinancial>
                    {
                        new()
                        {
                            InvoiceId = Constants.Recieve,
                            PaymentType = model.PaymentType,
                            PaymentNumber = model.PaymentNumber,
                            Description = model.PaymentDescription,
                            Demands = documentToUpdate.TotalOutput.GetValueOrDefault(),
                            Owes = 0,
                            DatumF = model.DateReceived,
                            PaymentDate = model.PaymentDate,
                            Time = DateTime.UtcNow,
                            DateTimeChanges = DateTime.UtcNow,
                            DocumentTypId = 4,
                            CustomerId = documentToUpdate.Customer.Id,
                            DocumentId = documentToUpdate.Id,
                            Status = PaymentStatus.Платено
                        }
                    };

                    if (documentToUpdate.Customer.ActivityId != 1 && documentToUpdate.Books
                             .Any(x => x.ArticleNotes != null && x.ArticleNotes.Contains("резервен фонд", StringComparison.OrdinalIgnoreCase)))
                    {
                        listToAdd.Add(new BookFinancial
                        {
                            InvoiceId = 1201, // Заменет Constants.Reserve
                            PaymentType = model.PaymentType,
                            Time = DateTime.UtcNow,
                            PaymentNumber = model.PaymentNumber,
                            DateTimeChanges = DateTime.UtcNow,
                            PaymentDate = model.PaymentDate,
                            Description = model.PaymentDescription,
                            DocumentId = documentToUpdate.Id,
                            Demands = documentToUpdate.Books
                                .FirstOrDefault(x => x.ArticleNotes != null && x.ArticleNotes.Contains("резервен фонд", StringComparison.OrdinalIgnoreCase))
                                ?.Total ?? 0,
                            Owes = 0,
                            CustomerId = documentToUpdate.Customer.Id,
                            DocumentTypId = 4,
                            DatumF = model.DateReceived,
                            Status = PaymentStatus.Платено
                        });
                    }

                    _unitOfWork.BookFinancials.AddRange(listToAdd);
                }
                _unitOfWork.Documents.Update(documentToUpdate);
            }
            catch (DbUpdateConcurrencyException)
            {
            }
        }

        //public async Task<IActionResult> Edit(int? id)
        //{
        //    if (id == null) return NotFound();

        //    var documentEntity = await _unitOfWork.Documents.GetByIdAsync(x => x.Id == id.Value, d => d
        //        .Include(x => x.Books)
        //        .Include(d => d.Customer));

        //    if (documentEntity == null) return NotFound();

        //    var document = App.FullMapper.Map<DocumentViewModel>(documentEntity);
        //    document.Company = _config.Value;
        //    var debt = _unitOfWork.Documents.GetAll().Where(x => x.CustomerId == document.CustomerId && x.PaymentStatus != 0);

        //    if (debt != null && debt.Any())
        //    {
        //        var allParts = debt.OrderBy(x => x.Id)
        //            .SelectMany(x => x.ToDocument.Split(',', StringSplitOptions.RemoveEmptyEntries))
        //            .ToList();

        //        var distinctExceptLast = allParts
        //            .Reverse<string>()
        //            .Skip(1)
        //            .Reverse()
        //            .Distinct()
        //            .ToList();

        //        if (distinctExceptLast != null && distinctExceptLast.Any() && distinctExceptLast.Count() >= 8)
        //        {
        //            document.Debt = " : " + debt.Sum(x => x.TotalOutput ?? 0);
        //        }
        //        else
        //        {
        //            document.Debt = string.Join(",", distinctExceptLast) + " : " + debt.Sum(x => x.TotalOutput ?? 0);
        //        }
        //    }
        //    ViewData["CustomerId"] = new SelectList(_unitOfWork.Customers.GetAll().Where(x => !x.Hide), "Id", "Name", document.CustomerId);
        //    return PartialView("_DocumentDetailPartial", document);
        //}

        //[HttpPost]
        //[ValidateAntiForgeryToken]
        //public async Task<IActionResult> Edit(int id, DocumentViewModel document)
        //{
        //    if (id != document.Id) return NotFound();

        //    if (ModelState.IsValid)
        //    {
        //        try
        //        {
        //            var documentEntity = App.FullMapper.Map<Document>(document);
        //            _unitOfWork.Documents.Update(documentEntity);
        //            await _unitOfWork.SaveChangesAsync();
        //        }
        //        catch (DbUpdateConcurrencyException)
        //        {
        //            if (!InvoiceExists(document.Id)) return NotFound();
        //            throw;
        //        }

        //        return RedirectToAction(nameof(Index));
        //    }
        //    ViewData["CustomerId"] = new SelectList(_unitOfWork.Customers.GetAll().Where(x => !x.Hide), "Id", "Name", document.CustomerId);
        //    return View(document);
        //}

        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null) return NotFound();

            var invoice = await _unitOfWork.Documents.GetByIdAsync(x => x.Id == id.Value, x => x.Include(i => i.Books));

            if (invoice == null) return NotFound();

            return View(invoice);
        }

        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var invoice = await _unitOfWork.Documents.GetByIdAsync(x => x.Id == id);
            if (invoice != null)
            {
                _unitOfWork.Documents.Delete(invoice);
            }

            await _unitOfWork.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        private bool InvoiceExists(int id)
        {
            return _unitOfWork.Documents.Query().Any(e => e.Id == id);
        }

        /// <summary>
        /// Фактури за еден објект и месец — за изборот во „Извади сметки“ (само читање).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> InvoicesForPrint(int buildingId, int year, int month)
        {
            if (buildingId <= 0 || month < 1 || month > 12 || year < 2000)
                return Json(Array.Empty<object>());

            var from = new DateOnly(year, month, 1);
            var to = from.AddMonths(1);

            var docs = await _unitOfWork.Documents.Query()
                .AsNoTracking()
                .Where(d => d.Customer != null && d.Customer.BuildingId == buildingId
                            && d.Date.HasValue && d.Date.Value >= from && d.Date.Value < to)
                .OrderBy(d => d.Number)
                .Select(d => new
                {
                    d.Id,
                    d.Number,
                    Customer = d.Customer!.CustomerInfo,
                    d.Date,
                    d.ToDocument,
                    d.TotalOutput,
                    d.PaymentStatus
                })
                .ToListAsync();

            var mk = new System.Globalization.CultureInfo("mk-MK");
            return Json(docs.Select(d => new
            {
                id = d.Id,
                number = d.Number,
                customer = d.Customer,
                date = d.Date?.ToString("dd.MM.yyyy"),
                period = d.ToDocument,
                total = ((double)(d.TotalOutput ?? 0)).ToString("N2", mk),
                paid = d.PaymentStatus == PaymentStatus.Платено
            }));
        }

        /// <summary>
        /// „Извади сметки“: ги спојува избраните фактури во еден PDF.
        /// Ист изглед и иста пресметка на долг како „Креирај, Принтај“ (PrintDocuments).
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CombineAndDownloadPdfs(int buildingId, string? documentIds)
        {
            var ids = (documentIds ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out var id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            if (ids.Count == 0)
                return BadRequest("Изберете најмалку една сметка.");

            var building = await _unitOfWork.Buildings.Query()
                .Include(b => b.Customers)
                .FirstOrDefaultAsync(b => b.Id == buildingId);
            if (building == null)
                return BadRequest("Објектот не е пронајден.");

            var documents = _unitOfWork.Documents
                .GetAll(q => q
                    .Where(d => ids.Contains(d.Id))
                    .Include(d => d.Customer)
                    .Include(d => d.Books))
                .OrderBy(d => d.Number)
                .ToList();

            if (documents.Count == 0)
                return BadRequest("Сметките не се пронајдени.");

            var result = await PrintDocuments(documents, building, false);
            return result ?? BadRequest("Не може да се креира PDF.");
        }

        public async Task<IActionResult> PrintDocuments(List<Document> documents, Building building, bool send)
        {
            if (documents != null && documents.Any())
            {
                double total = 0;
                double owes = 0;
                double demands = 0;

                if (building.CustomerRefId != null && building.Customers != null && building.Customers.Any() && building.Customers.Count() <= 1)
                {
                    total = (double)await _unitOfWork.Documents.Query().Where(x => x.CustomerId == building.CustomerRefId && x.PaymentStatus == PaymentStatus.Неплатено).SumAsync(x => x.TotalOutput);
                }
                else
                {
                    var results = GetFilteredBookFinancials(1201, building.Id).ToList();
                    demands = results.Where(x => !x.DontSum).Sum(su => su.Demands);
                    owes = results.Where(x => !x.DontSum).Sum(su => su.Owes);

                    total = owes - demands;
                }

                PdfDocument endDoc = new PdfDocument();
                MemoryStream pdfStream = new MemoryStream();

                foreach (var item in documents)
                {
                    var document = App.FullMapper.Map<DocumentViewModel>(item);
                    if (document == null) continue;

                    document.TotalBuildingDemands = (int)demands;
                    document.TotalBuildingOwes = (int)owes;
                    var debtCustomerId = item.CustomerId;
                    var debt = _unitOfWork.Documents.GetAll(q => q.Where(x => x.CustomerId == debtCustomerId && x.PaymentStatus != 0)).ToList();

                    if (debt != null && debt.Any())
                    {
                        var allParts = debt
                             .OrderBy(x => x.Id)
                             .SelectMany(x => (x.ToDocument ?? (x.DateReceived?.ToString("yyyy-MM") ?? string.Empty)).Split(',', StringSplitOptions.RemoveEmptyEntries))
                             .ToList();

                        var distinctExceptLast = allParts
                            .Reverse<string>()
                            .Skip(1)
                            .Reverse()
                            .Distinct()
                            .ToList();

                        document.Debt = string.Join(",", distinctExceptLast) + " : " + debt.Sum(x => x.TotalOutput ?? 0);
                    }
                    document.Company = App.FullMapper.Map<CompanyConfig>(_config.Value);
                    document.IsForPdf = true;

                    if (send && !string.IsNullOrEmpty(document?.Customer?.Email))
                    {
                        await CreateAndSend(document);
                    }
                    else
                    {
                        string htmlContent = await RenderPartialViewToStringAsync("~/Views/Shared/_DocumentDetailPartialPrint.cshtml", document);

                        var request = _httpContextAccessor?.HttpContext?.Request;
                        string baseUrl = $"{request?.Scheme}://{request?.Host.Value}/";

                        HtmlToPdf converter = new HtmlToPdf();
                        PdfSpeed.UseA4(converter);
                        htmlContent = PdfSpeed.Prepare(converter, htmlContent);
                        PdfDocument doc = converter.ConvertHtmlString(htmlContent, baseUrl);

                        endDoc.Append(doc);
                    }
                }

                byte[] pdf = endDoc.Save();
                endDoc.Close();

                FileResult fileResult = new FileContentResult(pdf, "application/pdf");
                var dateOnly = documents.FirstOrDefault().Date;
                if (dateOnly != null)
                    fileResult.FileDownloadName = $"{building?.Name}_{dateOnly.Value.Month}_{dateOnly.Value.Year}.pdf";

                return fileResult;
            }
            return null;
        }

        private List<BookFinancialInfoViewModel> GetFilteredBookFinancials(int? invoiceId, int buildingId)
        {
            var query = _unitOfWork.BookFinancials.GetBuldingReserve(buildingId, invoiceId ?? 1201); // Заменет (int)InvoiceTyp.Reserve со 1201

            return query.Select(bf => new BookFinancialInfoViewModel
            {
                Id = bf.Id,
                Status = bf.Status,
                InvoiceId = bf.InvoiceId ?? 0,
                Description = bf.Description ?? "",
                DocumentTypId = bf.DocumentTypId ?? 0,
                DatumF = bf.DatumF ?? DateOnly.MinValue,
                Owes = bf.Owes,
                Demands = bf.Demands,
                DontSum = bf.DontSum
            }).ToList();
        }
    }
}