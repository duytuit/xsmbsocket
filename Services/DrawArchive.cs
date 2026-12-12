using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AngleSharp.Html.Parser;
using xsmbsocket.Models;

namespace xsmbsocket.Services
{
    public static class DrawArchive
    {
        // Indexed by DayOfWeek, starting on Sunday.
        private static readonly string[] South = {
            "TG:Tiền Giang|KG:Kiên Giang|DL:Đà Lạt", "HCM:TP HCM|DT:Đồng Tháp|CM:Cà Mau",
            "BTR:Bến Tre|VT:Vũng Tàu|BL:Bạc Liêu", "DN:Đồng Nai|CT:Cần Thơ|ST:Sóc Trăng",
            "TN:Tây Ninh|AG:An Giang|BTH:Bình Thuận", "VL:Vĩnh Long|BD:Bình Dương|TV:Trà Vinh",
            "HCM:TP HCM|LA:Long An|BP:Bình Phước|HG:Hậu Giang"
        };
        private static readonly string[] Central = {
            "KH:Khánh Hòa|KT:Kon Tum|TTH:Huế", "PY:Phú Yên|TTH:Huế",
            "DL:Đắk Lắk|QNA:Quảng Nam", "DNA:Đà Nẵng|KH:Khánh Hòa",
            "QB:Quảng Bình|BDI:Bình Định|QT:Quảng Trị", "GL:Gia Lai|NT:Ninh Thuận",
            "DNA:Đà Nẵng|QNG:Quảng Ngãi|DNO:Đắk Nông"
        };

        public static IEnumerable<XoSoResult> Expected(DateTime day, string region)
        {
            var schedule = region switch {
                "mb" => "Xổ Số Miền Bắc:Miền Bắc",
                "mn" => South[(int)day.DayOfWeek],
                "mt" => Central[(int)day.DayOfWeek],
                _ => throw new ArgumentException(nameof(region))
            };
            foreach (var station in schedule.Split('|'))
            {
                var fields = station.Split(':');
                var draw = new XoSoResult { Region = region, DrawDate = day,
                    ProvinceCode = fields[0], ProvinceName = fields[1] };
                LotteryResultIdentity.Normalize(draw);
                yield return draw;
            }
        }

        public static List<XoSoResult> Parse(string html, DateTime day, string region)
        {
            using var doc = new HtmlParser().ParseDocument(html);
            if (doc.Title == null || !doc.Title.StartsWith("XS" + region + " ", StringComparison.OrdinalIgnoreCase)
                || !doc.Title.Contains(day.ToString("dd'/'MM'/'yyyy", System.Globalization.CultureInfo.InvariantCulture)))
                throw new InvalidDataException("Unexpected archive date or region.");

            var table = doc.QuerySelector("table") ?? throw new InvalidDataException("Missing table.");
            var draws = Expected(day, region).ToList();
            bool north = region == "mb";
            if (!north)
            {
                var headers = table.QuerySelectorAll("thead th").Skip(1)
                    .Select(h => LotteryResultIdentity.Key(h.TextContent)).ToList();
                if (headers.Count != draws.Count || headers.Distinct().Count() != draws.Count ||
                    draws.Any(d => !headers.Contains(LotteryResultIdentity.Key(d.ProvinceName))))
                    throw new InvalidDataException("Unexpected station list.");
                draws = draws.OrderBy(d => headers.IndexOf(LotteryResultIdentity.Key(d.ProvinceName))).ToList();
            }

            var labels = north ? "ĐB G1 G2 G3 G4 G5 G6 G7" : "G8 G7 G6 G5 G4 G3 G2 G1 ĐB";
            var counts = north ? "11264634" : "113172111";
            var widths = north ? "55554432" : "234455556";
            var rows = table.QuerySelectorAll("tbody tr").Select(tr => tr.QuerySelectorAll("td"))
                .Where(c => c.Length > 0 && (c[0].TextContent.Trim().StartsWith("G.") || c[0].TextContent.Trim() == "ĐB")).ToList();
            if (rows.Count != counts.Length) throw new InvalidDataException("Incomplete draw.");
            int i = 0;
            foreach (var label in labels.Split(' '))
            {
                var cells = rows[i];
                if (cells.Length != draws.Count + 1 || cells[0].TextContent.Trim().Replace("G.ĐB", "ĐB").Replace("G.", "G") != label)
                    throw new InvalidDataException("Unexpected prize row.");
                for (int col = 0; col < draws.Count; col++)
                {
                    var numbers = cells[col + 1].QuerySelectorAll("span")
                        .Select(n => n.TextContent.Trim()).ToList();
                    if (numbers.Count != counts[i] - '0' ||
                        numbers.Any(n => n.Length != widths[i] - '0' || n.Any(c => c < '0' || c > '9')))
                        throw new InvalidDataException("Invalid numbers for " + label);
                    draws[col].Prizes.Add(new XoSoPrize { PrizeName = label, Numbers = numbers });
                }
                i++;
            }
            return draws;
        }
    }
}

