namespace Reserve;

public static class QuotaTip
{
    public static string Format(string mode,Reading? data,DateTimeOffset now)
    {
        var lines=new List<string>{"Save My Quota · "+mode};
        if(data?.Fresh(now)==true)
        {
            foreach(var minutes in new[]{300,10080})
            {
                var w=data.Windows.FirstOrDefault(w=>w.Minutes==minutes && w.Reset>now);
                if(w==null) continue;
                var left=w.Reset-now;
                var eta=left.TotalDays>=1?Ui.F("{0}天{1}时",left.Days,left.Hours):
                    left.TotalHours>=1?Ui.F("{0}时{1}分",left.Hours,left.Minutes):Ui.F("{0}分",Math.Ceiling(left.TotalMinutes));
                lines.Add(Ui.F("{0} {1}% · {2:MM/dd HH:mm} 重置（{3}后）",Ui.T(minutes==300?"5 小时":"每周"),w.Remaining,w.Reset.LocalDateTime,eta));
            }
            var card=data.CardLabel(now);
            if(card.Length!=0) lines.Add(card.Replace('\n',' '));
        }
        string result=string.Join("\n",lines);
        return result.Length>127?result[..126]+"…":result;
    }
}
