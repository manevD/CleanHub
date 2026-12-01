using CleanHub.Attribute;
using CleanHub.Entities;
using CleanHub.Infrastructure.Data;
using CleanHub.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CleanHub.Controllers
{
    [RequireLogin]

    public class CustomersController(IUnitOfWork _unitOfWork, ApplicationDbMartiContext _context) : Controller
    {
        private static DateOnly DateFrom = DateOnly.FromDateTime(DateTime.Now);
        private static DateOnly DateTo = DateOnly.FromDateTime(DateTime.Now);
        public List<Building> BuildingsList { get; set; } = _unitOfWork.Buildings.GetAll().ToList();
        public List<Activity> ActivitiesList { get; set; } = _unitOfWork.Activities.GetAll().ToList();
        [HttpGet]
        public async Task<IActionResult> GetAllCustomers([FromServices] IMemoryCache cache)
        {
            var customers = await cache.GetOrCreateAsync("Customers", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);

                return await _unitOfWork.Customers
                    .Query()
                    .Where(x => !x.Hide)
                    .Select(c => new CustomerViewModel
                    {
                        Id = c.Id,
                        CustomerInfo = c.CustomerInfo,
                    }).ToListAsync();
            });

            return Json(customers);
        }
        // GET: Customers
        [Route("Станари")]
        public async Task<IActionResult> Index()
        {

            var customers = await _unitOfWork.Customers
                .Query()
                .Where(x => !x.Hide)
                .Select(c => new CustomerViewModel
                {
                    Id = c.Id,
                    CustomerInfo = c.CustomerInfo ?? string.Empty,
                    Email = c.Email,
                    Subscription = c.Subscription ?? 0,
                    PhoneNumber = c.PhoneNumber,
                    Inactive = c.Inactive ?? false,
                    Adress = c.Adress
                }).ToListAsync();

            return View(customers);
        }


        public async Task<IActionResult> Details(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }

            var customer = await _unitOfWork.Customers.GetByIdAsync(cus => cus.Id == id, x => x.Include(c => c.Activity).Include(c => c.Documents));
            if (customer == null)
            {
                return NotFound();
            }
            var customerViewModel = App.FullMapper.Map<CustomerViewModel>(customer);

            return View(customerViewModel);
        }

        // GET: Customers/Details/5
        public async Task<IActionResult> DetailsFiltered(int? id, string? dateFrom, string? dateTo)
        {
            if (id == null)
                return NotFound();

            DateFrom = !string.IsNullOrEmpty(dateFrom)
                ? DateOnly.ParseExact(dateFrom, "dd.MM.yyyy", null)
                : DateFrom;

            DateTo = !string.IsNullOrEmpty(dateTo)
                ? DateOnly.ParseExact(dateTo, "dd.MM.yyyy", null)
                : DateTo;

            ViewBag.DateFrom = DateFrom.ToString("dd.MM.yyyy");
            ViewBag.DateTo = DateTo.ToString("dd.MM.yyyy");

            var customer = await _unitOfWork.Customers.GetByIdAsync(x => x.Id == id, c => c.Include(cust => cust.Documents));

            if (customer == null)
                return NotFound();

            // Filtere Dokumente nach Datum
            if (customer.Documents != null)
            {
                customer.Documents = customer.Documents
                    .Where(d => d.Date >= DateFrom && d.Date <= DateTo)
                    .ToList();
            }

            var viewModel = App.FullMapper.Map<CustomerViewModel>(customer);
            return View("Details", viewModel);
        }

        // GET: Customers/Create
        public IActionResult CreateWithBuilding(int buildingId)
        {
            ViewData["ActivityId"] = new SelectList(ActivitiesList, "Id", "Name");
            ViewData["BuildingId"] = new SelectList(BuildingsList, "Id", "Name", buildingId);
            var customer = new CustomerViewModel
            {
                BuildingId = buildingId
            };
            return View(nameof(Create), customer);
        }

        public IActionResult CreateWithModel(CustomerViewModel customer)
        {
            ViewData["BuildingId"] = new SelectList(BuildingsList, "Id", "Name", customer.BuildingId);
            ViewData["ActivityId"] = new SelectList(ActivitiesList, "Id", "Name", customer.ActivityId);

            return View(nameof(Create), customer);
        }

        // GET: customers/Create
        [Route("КреирајСтанар")]
        [HttpGet("Create")] // Ermöglicht Zugriff auf /Customers/Create
        public IActionResult Create(int? buildingId, CustomerViewModel? customer)
        {
            customer ??= new CustomerViewModel();
            if (buildingId.HasValue)
                customer.BuildingId = buildingId.Value;

            ViewData["BuildingId"] = new SelectList(BuildingsList, "Id", "Name", customer.BuildingId);
            ViewData["ActivityId"] = new SelectList(ActivitiesList, "Id", "Name", customer.ActivityId);

            return View(customer);
        }

        // POST: customer/Create
        // To protect from overposting attacks, enable the specific properties you want to bind to.
        // For more details, see http://go.microsoft.com/fwlink/?LinkId=317598.
        [HttpPost("Create")]
        public async Task<IActionResult> Create(CustomerViewModel customer)
        {
            if (ModelState.IsValid)
            {
                var customerInfo = customer.CustomerInfo?.Trim();

                var customers = await _unitOfWork.Customers.GetAllAsync(
                    query => query.Where(x =>
                        x.CustomerInfo.ToLower() == customerInfo!.ToLower())
                );

                if (customers.Any())
                {
                    ModelState.AddModelError(
                        nameof(customer.CustomerInfo),
                        "Станарот со тоа име веќе постои");

                    PopulateViewData(customer.BuildingId, customer.ActivityId);
                    return View(customer);
                }

                var customerEntity = App.FullMapper.Map<Customer>(customer);
                customerEntity.CustomerInfo = customerInfo;
                customerEntity.Inactive = false;
                customerEntity.ActiveDatum = customer.ActiveDatum;
                customerEntity.EveryMonth = customer.ActivityId == 1 && customer.EveryMonth; // само за фирми (ActivityId = 1)

                _unitOfWork.Customers.Add(customerEntity);
                await _unitOfWork.SaveChangesAsync();

                var partner = new PartneriTest
                {
                    PartnerID = customerEntity.Id,
                    parAdresa = customerEntity.Adress,
                    Partner = customerEntity.CustomerInfo
                };

                _context.PartneriTest.Add(partner);
                await _context.SaveChangesAsync();

                return RedirectToAction(nameof(Index));
            }

            PopulateViewData(customer.BuildingId, customer.ActivityId);
            return View(customer);
        }

        // GET: customer/Edit/5
        [HttpGet]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }
            var customerEntity = await _unitOfWork.Customers.GetByIdAsync(c => c.Id == id, cu => cu.Include(cust => cust.Activity).Include(cus => cus.Documents));
            //if (customerEntity?.Documents != null && customerEntity.Documents.Any())
            //{
            //    foreach (var doc in customerEntity.Documents)
            //    {
            //        if (doc.ToDocument != null)
            //        {
            //            var year = DocumentService.ExtractYear(doc.ToDocument);
            //            var month = DocumentService.ExtractMonth(doc.ToDocument);
            //            var searchCriteria = string.Concat(month, "/", year);

            //            var bookFinancial = await _context.BookFinancials.FirstOrDefaultAsync(x => x.Description != null && x.Description.Contains(searchCriteria) && x.InvoiceId == Constants.Recieve);
            //            doc.PaymentStatus = DocumentService.GetStatus(bookFinancial, doc);
            //        }
            //    }
            //}
            var customer = App.FullMapper.Map<CustomerViewModel>(customerEntity);

            PopulateViewData(customer.BuildingId, customer.ActivityId);

            return View(customer);
        }

        // POST: customers/Edit/5
        // To protect from overposting attacks, enable the specific properties you want to bind to.
        // For more details, see http://go.microsoft.com/fwlink/?LinkId=317598.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, CustomerViewModel customer)
        {
            if (id != customer.Id)
                return NotFound();

            if (!ModelState.IsValid)
                return View(customer);

            try
            {
                // TRACKED ENTITY LADEN
                var existingCustomer = await _unitOfWork.Customers
                    .GetByIdAsync(x => x.Id == id);

                if (existingCustomer == null)
                    return NotFound();

                // Prüfen ob Inaktiv gesetzt wurde
                var navigateToCreate =
                    (!existingCustomer.Inactive.HasValue && customer.Inactive == true)
                    || (existingCustomer.Inactive == false && customer.Inactive == true);

                // =========================
                // NUR SCALAR VALUES SETZEN
                // =========================

                existingCustomer.CustomerInfo = customer.CustomerInfo;
                existingCustomer.ApartmentUnit = customer.ApartmentUnit;
                existingCustomer.Adress = customer.Adress;
                existingCustomer.PhoneNumber = customer.PhoneNumber;
                existingCustomer.Email = customer.Email;
                existingCustomer.PartnerOpis = customer.PartnerOpis;
                existingCustomer.Hide = customer.Hide;
                existingCustomer.Web = customer.Web;
                existingCustomer.Inactive = customer.Inactive;
                existingCustomer.Garage = customer.Garage;
                // „Секој месец“ важи само за фирми (ActivityId = 1)
                existingCustomer.EveryMonth = customer.ActivityId == 1 && customer.EveryMonth;
                existingCustomer.InactiveDatum = customer.InactiveDatum;
                existingCustomer.ActiveDatum = customer.ActiveDatum;
                existingCustomer.SubscriptionDate = customer.SubscriptionDate;
                existingCustomer.BuildingId = customer.BuildingId;
                existingCustomer.ActivityId = customer.ActivityId;
                existingCustomer.PhysicalPerson = customer.PhysicalPerson;
                existingCustomer.Subscription = customer.Subscription;
                existingCustomer.SetCost = customer.SetCost;
                existingCustomer.SubscriptionDescription = customer.SubscriptionDescription;
                existingCustomer.PresmetajAdministrativniTrosoci = customer.PresmetajAdministrativniTrosoci;
                existingCustomer.PresmetajKomunalnaTaksaJavnoOsvetluvanje = customer.PresmetajKomunalnaTaksaJavnoOsvetluvanje;
                existingCustomer.PresmetajOdrzuvanjeLift = customer.PresmetajOdrzuvanjeLift;
                existingCustomer.PresmetajOdrzuvanjeSmetki = customer.PresmetajOdrzuvanjeSmetki;
                existingCustomer.PresmetajPotrosenaElektricnaEnergija = customer.PresmetajPotrosenaElektricnaEnergija;
                existingCustomer.PresmetajRezervenFond = customer.PresmetajRezervenFond;
                existingCustomer.PresmetajUpravitel = customer.PresmetajUpravitel;
                existingCustomer.PresmetajCistenjeVlez = customer.PresmetajCistenjeVlez;
                existingCustomer.OrderNumber = customer.OrderNumber;

                await _unitOfWork.SaveChangesAsync();

                var partner = await _context.PartneriTest
                    .FirstOrDefaultAsync(x => x.PartnerID == existingCustomer.Id);

                if (partner != null)
                {
                    partner.Partner = existingCustomer.CustomerInfo;
                    partner.parAdresa = existingCustomer.Adress;

                    await _context.SaveChangesAsync();
                }

                if (navigateToCreate)
                {
                    return RedirectToAction(
                        nameof(CreateWithModel),
                        new CustomerViewModel
                        {
                            BuildingId = customer.BuildingId
                        });
                }

                return RedirectToAction(nameof(Index));
            }
            catch (DbUpdateConcurrencyException)
            {
                if (await _unitOfWork.Customers
                    .GetByIdAsync(e => e.Id == customer.Id) == null)
                {
                    return NotFound();
                }

                throw;
            }
        }
        private void PopulateViewData(int? buildingId = null, int? activityId = null)
        {
            ViewData["BuildingId"] = new SelectList(BuildingsList, "Id", "Name", buildingId);
            ViewData["ActivityId"] = new SelectList(ActivitiesList, "Id", "Name", activityId);
        }
        // GET: customers/Delete/5
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null)
                return NotFound();

            var customer = await _unitOfWork.Customers.GetByIdAsync(c => c.Id == id, cu => cu.Include(cust => cust.BookFinancials).Include(cus => cus.Documents));

            if (customer == null)
                return NotFound();

            try
            {
                if (customer.Documents != null && customer.Documents.Any())
                {
                    var documents = customer.Documents;
                    _unitOfWork.Documents.DeleteRange(documents);
                }
                if (customer.BookFinancials != null && customer.BookFinancials.Any())
                {
                    var bookFinancials = customer.BookFinancials;
                    _unitOfWork.BookFinancials.DeleteRange(bookFinancials);
                }

                _unitOfWork.Customers.Delete(customer);
                await _unitOfWork.SaveChangesAsync();
                var partnerToDelete = _context.PartneriTest.FirstOrDefault(x => x.PartnerID == id);
                if (partnerToDelete != null)
                {
                    _context.PartneriTest.Remove(partnerToDelete);
                    _context.SaveChanges();
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Löschen fehlgeschlagen: " + ex.Message;
            }

            return RedirectToAction(nameof(Index));
        }

        private bool CustomertExists(int id)
        {
            var customer = _unitOfWork.Customers.GetByIdAsync(e => e.Id == id).Result;
            return customer != null;
        }
    }
}