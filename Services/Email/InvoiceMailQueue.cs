using System.Net;
using System.Net.Mail;
using System.Text.Json;
using CleanHub.Config;
using CleanHub.Helpers;
using Microsoft.Extensions.Options;
using SelectPdf;

namespace CleanHub.Services.Email
{
    /// <summary>
    /// Е-пошта со фактура (PDF во прилог) за праќање во позадина.
    /// HTML-от на фактурата се прави во барањето; PDF-от и SMTP праќањето во позадина.
    /// </summary>
    public sealed class InvoiceMailJob
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string To { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Body { get; set; } = "";
        public string AttachmentName { get; set; } = "faktura.pdf";
        public string Html { get; set; } = "";
        public string? BaseUrl { get; set; }
        public int? DocumentId { get; set; }
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Редица за е-пошта што ПРЕЖИВУВА рестарт на хостингот:
    /// секоја порака е датотека во App_Data/MailQueue (се брише откако ќе се прати).
    /// По 5 неуспешни обиди пораката оди во App_Data/MailQueue/failed.
    /// </summary>
    public class InvoiceMailQueue
    {
        private readonly SemaphoreSlim _signal = new(0);

        public InvoiceMailQueue(IWebHostEnvironment env)
        {
            QueueDir = Path.Combine(env.ContentRootPath, "App_Data", "MailQueue");
            FailedDir = Path.Combine(QueueDir, "failed");
            Directory.CreateDirectory(QueueDir);
            Directory.CreateDirectory(FailedDir);
        }

        public string QueueDir { get; }
        public string FailedDir { get; }

        public async Task EnqueueAsync(InvoiceMailJob job)
        {
            var path = Path.Combine(QueueDir, $"{job.CreatedUtc:yyyyMMddHHmmssfff}_{job.Id}.json");
            var tmp = path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(job));
            File.Move(tmp, path, overwrite: true); // работникот не чита половично запишана датотека
            _signal.Release();
        }

        public IEnumerable<string> PendingFiles() =>
            Directory.EnumerateFiles(QueueDir, "*.json").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal);

        /// <summary>Чека нова порака или истек на времето (за повторни обиди).</summary>
        public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
        {
            try { await _signal.WaitAsync(timeout, ct); }
            catch (OperationCanceledException) { }
        }

        public int PendingCount => Directory.EnumerateFiles(QueueDir, "*.json").Count();
        public int FailedCount => Directory.EnumerateFiles(FailedDir, "*.json").Count();
    }

    /// <summary>Работник во позадина: HTML -> PDF и SMTP праќање, една по една порака.</summary>
    public class InvoiceMailHostedService : BackgroundService
    {
        private const int MaxAttempts = 5;

        private readonly InvoiceMailQueue _queue;
        private readonly IOptions<SMTPConfig> _smtp;
        private readonly ILogger<InvoiceMailHostedService> _logger;

        public InvoiceMailHostedService(InvoiceMailQueue queue, IOptions<SMTPConfig> smtp, ILogger<InvoiceMailHostedService> logger)
        {
            _queue = queue;
            _smtp = smtp;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var file in _queue.PendingFiles().ToList())
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    await ProcessAsync(file);
                }

                // нова порака го буди веднаш; инаку проверка на 30 секунди (повторни обиди)
                await _queue.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken);
            }
        }

        private async Task ProcessAsync(string file)
        {
            InvoiceMailJob? job;
            try
            {
                job = JsonSerializer.Deserialize<InvoiceMailJob>(await File.ReadAllTextAsync(file));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Е-пошта: неисправна датотека во редицата {File}", file);
                MoveToFailed(file);
                return;
            }

            if (job == null) { MoveToFailed(file); return; }
            if (job.NextAttemptUtc > DateTime.UtcNow) return;

            try
            {
                await SendAsync(job);
                File.Delete(file);
                _logger.LogInformation("Е-пошта: фактура (док. {DocumentId}) пратена на {To}", job.DocumentId, job.To);
            }
            catch (Exception ex)
            {
                job.Attempts++;
                job.LastError = ex.InnerException?.Message ?? ex.Message;
                job.NextAttemptUtc = DateTime.UtcNow.AddMinutes(2 * job.Attempts);

                _logger.LogWarning(ex, "Е-пошта: обид {Attempt}/{Max} не успеа за {To} (док. {DocumentId})",
                    job.Attempts, MaxAttempts, job.To, job.DocumentId);

                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(job));
                if (job.Attempts >= MaxAttempts)
                    MoveToFailed(file);
            }
        }

        private void MoveToFailed(string file)
        {
            try { File.Move(file, Path.Combine(_queue.FailedDir, Path.GetFileName(file)), overwrite: true); }
            catch (Exception ex) { _logger.LogError(ex, "Е-пошта: не може да се премести {File}", file); }
        }

        /// <summary>Исто како порано CreateAndSend: PDF од HTML-от и SMTP со истите поставки.</summary>
        private Task SendAsync(InvoiceMailJob job)
        {
            return Task.Run(async () =>
            {
                var converter = new HtmlToPdf();
                var html = PdfSpeed.Prepare(converter, job.Html);
                PdfDocument doc = string.IsNullOrWhiteSpace(job.BaseUrl)
                    ? converter.ConvertHtmlString(html)
                    : converter.ConvertHtmlString(html, job.BaseUrl);

                try
                {
                    using var pdfStream = new MemoryStream();
                    doc.Save(pdfStream);
                    pdfStream.Position = 0;

                    var smtp = _smtp.Value;
                    using var smtpClient = new SmtpClient(smtp.Server);
                    smtpClient.Credentials = new NetworkCredential(smtp.Email, smtp.Passwort);
                    smtpClient.EnableSsl = true;

                    using var message = new MailMessage();
                    message.From = new MailAddress(smtp.Email);
                    message.To.Add(job.To);
                    message.Subject = job.Subject;
                    message.Body = job.Body;
                    message.Attachments.Add(new Attachment(pdfStream, job.AttachmentName));

                    smtpClient.UseDefaultCredentials = false;
                    await smtpClient.SendMailAsync(message);
                }
                finally
                {
                    doc.Close();
                }
            });
        }
    }
}
