#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ChronicleR32(Cn110StoryBookStore history, IReadOnlyDictionary<int,int> chapters,
    Func<int,PvfContentRecord?> findQuest, Func<string,string> expand)
{
    const int ChaptersPerPage = 8, CharsPerPage = 72;
    const string Usage = "编年史：#pal chron 页码，#pal chapter 章节号 [页码]。";

    public string Browse(long account, long character, Cn110FriendCommand command)
    {
        if (command.Verb is not ("chron" or "chapter")) return Usage;
        try
        {
            var complete = history.ReadView(account,character).Where(x=>x.Completed).Select(x=>(int)x.Quest).ToHashSet();
            if (command.Verb=="chron")
            {
                var unlocked = chapters.Where(x=>complete.Contains(x.Value)).Select(x=>x.Key).Order().ToArray();
                if (unlocked.Length==0) return "本账号尚无已解锁的编年史章节。";
                int pages=(unlocked.Length-1)/ChaptersPerPage+1;
                if (command.Peer<1 || command.Peer>pages) return $"编年史共 {pages} 页。";
                var ids=unlocked.Skip(((int)command.Peer-1)*ChaptersPerPage).Take(ChaptersPerPage);
                return $"编年史 {command.Peer}/{pages} 页：{string.Join("、",ids)}。用 #pal chapter 章节号 回看。";
            }
            if (command.Peer is <0 or >int.MaxValue || !chapters.TryGetValue((int)command.Peer,out var quest) ||
                !complete.Contains(quest)) return "本账号尚未解锁该章节。";
            var record=findQuest(quest);
            if (record?.Id!=quest) return "当前资源未提供本章任务文本。";
            var lines = new List<string>();
            foreach (string field in new[]{"[name]","[explain]"})
            {
                if (!record.Sections.TryGetProperty(field,out var sections) || sections.ValueKind!=JsonValueKind.Array) continue;
                foreach (var row in sections.EnumerateArray())
                {
                    if (row.ValueKind!=JsonValueKind.Array) continue;
                    foreach (var cell in row.EnumerateArray())
                    {
                        if (cell.ValueKind!=JsonValueKind.String) continue;
                        var text=expand(cell.GetString()!);
                        if (!string.IsNullOrWhiteSpace(text)) lines.Add(text);
                    }
                }
            }
            var textBody=string.Join(" ",string.Join(" ",lines).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
            if (textBody.Length==0) return $"第 {command.Peer} 章已解锁，任务 {quest} 缺少回看文字。";
            var starts=StringInfo.ParseCombiningCharacters(textBody);
            int totalPages=(starts.Length-1)/CharsPerPage+1;
            int page=1;
            if (command.Text.Length>0 && (!int.TryParse(command.Text,NumberStyles.None,CultureInfo.InvariantCulture,out page) ||
                page<1 || page>totalPages)) return $"本章共 {totalPages} 页。";
            var begin=starts[(page-1)*CharsPerPage];
            var end=page==totalPages ? textBody.Length : starts[page*CharsPerPage];
            return $"第 {command.Peer} 章（{page}/{totalPages}） {textBody[begin..end]}";
        }
        catch (Exception ex) when (ex is InvalidDataException or PvfFormatException or IOException or SqliteException or JsonException)
        { return "编年史资源或存档暂不可用。"; }
    }
}
