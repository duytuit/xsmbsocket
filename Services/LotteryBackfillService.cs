using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using xsmbsocket.Lotterys.Repositories;
using xsmbsocket.Shares;

namespace xsmbsocket.Services
{
    public sealed class LotteryBackfillService : BackgroundService
    {
        private readonly IServiceScopeFactory scopes;
        private readonly IHttpClientFactory clients;
        private readonly ILogger<LotteryBackfillService> log;
        private readonly Queue<string> pending = new();
        private readonly HashSet<string> failures = new();

        public LotteryBackfillService(IServiceScopeFactory scopes, IHttpClientFactory clients,
            ILogger<LotteryBackfillService> log)
        {
            this.scopes = scopes;
            this.clients = clients;
            this.log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await CheckAsync(token);
                    failures.Remove("SQL");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    log.LogError(ex, "Lottery history check failed.");
                    if (failures.Add("SQL")) pending.Enqueue("Xổ số: không kiểm tra được dữ liệu. Vui lòng xem log.");
                }
                await NotifyAsync(token);
                await Task.Delay(TimeSpan.FromHours(1), token);
            }
        }

        private async Task CheckAsync(CancellationToken token)
        {
            using var scope = scopes.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<XoSoRepository>();
            using var http = clients.CreateClient("XoSo");
            var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7));
            var end = now.Date.AddDays(now.Hour >= 19 ? 1 : 0);
            // Respect the six-month retention policy and the start of recorded history.
            var history = (await repo.GetDrawsAsync(now.Date.AddMonths(-6), end, token))
                .ToLookup(d => d.DrawDate.Date);
            var start = history.Select(g => g.Key).DefaultIfEmpty(end.AddDays(-1)).Min();
            for (var day = end.AddDays(-1); day >= start; day = day.AddDays(-1))
            {
                foreach (var region in new[] { "mn", "mt", "mb" })
                {
                    token.ThrowIfCancellationRequested();
                    var key = $"{day:dd-MM-yyyy} XS{region.ToUpperInvariant()}";
                    var added = new List<string>();
                    try
                    {
                        var missing = DrawArchive.Expected(day, region)
                            .Where(d => !history[day].Any(h => LotteryResultIdentity.Matches(h, d))).ToList();
                        if (missing.Count > 0)
                        {
                            var url = $"https://xosodaiphat.com/xs{region}-{day:dd-MM-yyyy}.html";
                            var html = await http.GetStringAsync(url, token);
                            var draws = DrawArchive.Parse(html, day, region);
                            foreach (var draw in draws.Where(d => missing.Any(m => LotteryResultIdentity.Matches(m, d))))
                                if (await repo.InsertIfMissingAsync(draw, token)) added.Add(draw.ProvinceName);
                        }
                        failures.Remove(key);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        log.LogWarning(ex, "Could not restore {Draw}", key);
                        if (failures.Add(key)) pending.Enqueue($"{key}: chưa lấy bù được, sẽ thử lại sau 1 giờ.");
                    }
                    if (added.Count > 0)
                    {
                        var message = $"{key}: đã lấy bù {string.Join(", ", added)}.";
                        log.LogInformation("{Message}", message);
                        pending.Enqueue(message);
                    }
                }
            }
        }

        private async Task NotifyAsync(CancellationToken token)
        {
            while (pending.Count > 0 && !token.IsCancellationRequested)
            {
                var batch = pending.Take(20).ToArray();
                try
                {
                    if (!await Helper.SendTelegramMessageAsync(string.Join("\n", batch)))
                    {
                        log.LogWarning("Telegram rejected the lottery report. Retrying next check.");
                        return;
                    }
                    foreach (var message in batch) pending.Dequeue();
                }
                catch (Exception)
                {
                    // Telegram's request URL contains the bot secret.
                    log.LogWarning("Telegram unavailable. Retrying next check.");
                    return;
                }
            }
        }
    }
}
