using System;
using System.Collections.Generic;
using GmTool.Core.Models;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public sealed class SearchService
    {
        private readonly IndexService _index;
        private readonly PvfService _pvf;
        private readonly object _cacheLock = new object();

        // Single-entry query cache so paging & sorting in UI never re-scans or hits MySQL
        private string _cacheKey = "";
        private string _sortedProp = "";
        private string _sortedOrder = "";
        private List<GroupAcc> _cachedList;
        private long _cachedQtyTotal;

        public SearchService(IndexService index, PvfService pvf)
        {
            _index = index;
            _pvf = pvf;
        }

        public Dictionary<string, object> GetStatus()
        {
            return _index.GetStatus();
        }

        public Dictionary<string, object> StartScan()
        {
            return _index.StartScan();
        }

        public Dictionary<string, object> PollJob()
        {
            return _index.PollJob();
        }

        public Dictionary<string, object> Cancel()
        {
            return _index.Cancel();
        }

        public Dictionary<string, object> SearchItem(
            int itemId,
            IEnumerable<string> locations = null,
            int limit = 2000,
            int page = 1,
            int pageSize = 0,
            string sortProp = "qty",
            string sortOrder = "descending")
        {
            bool pagedMode = pageSize > 0 || itemId <= 0;
            if (pagedMode)
            {
                if (pageSize <= 0) pageSize = 50;
                if (pageSize < 1) pageSize = 1;
                if (pageSize > 200) pageSize = 200;
                if (page < 1) page = 1;
            }
            if (limit <= 0) limit = 2000;

            var locFilter = BuildLocFilter(locations);
            string locKey = BuildLocKey(locFilter);
            string normSortProp = string.IsNullOrEmpty(sortProp) ? "qty" : sortProp.Trim().ToLowerInvariant();
            bool asc = string.Equals(sortOrder, "ascending", StringComparison.OrdinalIgnoreCase);
            string normSortOrder = asc ? "ascending" : "descending";

            List<GroupAcc> list;
            long qtyTotal;

            lock (_cacheLock)
            {
                long idxVersion;
                Dictionary<int, IndexedCharMeta> charsByCno;
                Dictionary<int, string> accountsByUid;
                var rawHits = _index.GetItemsSnapshot(itemId, out idxVersion, out charsByCno, out accountsByUid);
                string key = string.Format("{0}:{1}:{2}", idxVersion, itemId, locKey);

                if (_cachedList == null || !string.Equals(_cacheKey, key, StringComparison.Ordinal))
                {
                    var grouped = new Dictionary<HolderItemKey, GroupAcc>(rawHits.Count);
                    long sumQty = 0;

                    for (int i = 0; i < rawHits.Count; i++)
                    {
                        var occ = rawHits[i];
                        if (!locFilter.Contains(occ.Loc)) continue;
                        sumQty += occ.Qty;

                        long holderKey = occ.Cno > 0 ? occ.Cno : -Math.Max(1, (long)occ.Uid);
                        var gKey = new HolderItemKey(holderKey, occ.ItemId);
                        GroupAcc acc;
                        if (!grouped.TryGetValue(gKey, out acc))
                        {
                            IndexedCharMeta cm = null;
                            if (occ.Cno > 0) charsByCno.TryGetValue(occ.Cno, out cm);
                            string acctName = "";
                            int resolvedUid = occ.Uid;
                            string charName;
                            if (cm != null)
                            {
                                if (resolvedUid <= 0) resolvedUid = cm.Uid;
                                charName = cm.Name ?? ("#" + occ.Cno);
                                acctName = cm.Account ?? "";
                            }
                            else
                            {
                                if (resolvedUid > 0) accountsByUid.TryGetValue(resolvedUid, out acctName);
                                charName = occ.Cno > 0 ? ("#" + occ.Cno) : "(账号仓库)";
                            }

                            acc = new GroupAcc
                            {
                                Uid = resolvedUid,
                                Cno = occ.Cno,
                                ItemId = occ.ItemId,
                                Name = charName,
                                Account = acctName ?? "",
                            };
                            grouped[gKey] = acc;
                        }
                        acc.Qty += occ.Qty;
                        acc.Slots.Add(occ);
                    }

                    _cachedList = new List<GroupAcc>(grouped.Values);
                    _cachedQtyTotal = sumQty;
                    _cacheKey = key;
                    _sortedProp = "";
                    _sortedOrder = "";
                }

                if (!string.Equals(_sortedProp, normSortProp, StringComparison.Ordinal) ||
                    !string.Equals(_sortedOrder, normSortOrder, StringComparison.Ordinal))
                {
                    if (normSortProp == "item_name")
                    {
                        for (int i = 0; i < _cachedList.Count; i++)
                        {
                            if (_cachedList[i].ItemName == null)
                                _cachedList[i].ItemName = _pvf.GetItemName(_cachedList[i].ItemId) ?? "";
                        }
                    }
                    SortGroupList(_cachedList, normSortProp, asc);
                    _sortedProp = normSortProp;
                    _sortedOrder = normSortOrder;
                }

                list = _cachedList;
                qtyTotal = _cachedQtyTotal;
            }

            int total = list.Count;
            int start = 0;
            int take;
            int pageCount = 1;
            bool limited = false;

            if (pagedMode)
            {
                pageCount = Math.Max(1, (total + pageSize - 1) / pageSize);
                if (page > pageCount) page = pageCount;
                start = (page - 1) * pageSize;
                take = Math.Min(pageSize, Math.Max(0, total - start));
            }
            else
            {
                limited = total > limit;
                take = limited ? limit : total;
            }

            string singleItemName = itemId > 0 ? _pvf.GetItemName(itemId) : "";
            var rows = new List<Dictionary<string, object>>(take);

            for (int i = 0; i < take; i++)
            {
                var g = list[start + i];
                PvfItemEntry entry;
                bool foundMeta = _pvf.TryGetItem(g.ItemId, out entry);
                string resolvedName = g.ItemName;
                if (resolvedName == null)
                {
                    resolvedName = foundMeta && !string.IsNullOrEmpty(entry.Name)
                        ? entry.Name
                        : (itemId > 0 && !string.IsNullOrEmpty(singleItemName) ? singleItemName : ("代码 " + g.ItemId));
                    g.ItemName = resolvedName;
                }

                var detailParts = new List<string>();
                int show = Math.Min(4, g.Slots.Count);
                var slotDtos = new List<Dictionary<string, object>>(g.Slots.Count);
                for (int j = 0; j < g.Slots.Count; j++)
                {
                    var s = g.Slots[j];
                    if (j < show)
                        detailParts.Add(string.Format("{0}#{1}", s.Part, s.Slot));
                    slotDtos.Add(new Dictionary<string, object>
                    {
                        { "loc", s.Loc },
                        { "slot", s.Slot },
                        { "part", s.Part },
                        { "qty", s.Qty },
                    });
                }
                if (g.Slots.Count > 4)
                    detailParts.Add(string.Format("等{0}处", g.Slots.Count));

                rows.Add(new Dictionary<string, object>
                {
                    { "row_key", string.Format("{0}:{1}:{2}", g.Cno, g.Uid, g.ItemId) },
                    { "uid", g.Uid },
                    { "cno", g.Cno },
                    { "account", g.Account },
                    { "name", g.Name },
                    { "item_id", g.ItemId },
                    { "item_name", resolvedName },
                    { "rarity", foundMeta ? entry.Rarity : 0 },
                    { "item_type", foundMeta ? entry.ItemType : 0 },
                    { "qty", g.Qty },
                    { "detail", string.Join(", ", detailParts.ToArray()) },
                    { "slots", slotDtos },
                });
            }

            return new Dictionary<string, object>
            {
                { "item_id", itemId },
                { "item_name", singleItemName },
                { "all_items", itemId <= 0 },
                { "total", total },
                { "qty_total", qtyTotal },
                { "page", page },
                { "page_size", pagedMode ? pageSize : take },
                { "page_count", pageCount },
                { "limited", limited },
                { "rows", rows },
            };
        }

        private static HashSet<string> BuildLocFilter(IEnumerable<string> locations)
        {
            var locFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (locations != null)
            {
                foreach (string l in locations)
                {
                    string clean = (l ?? "").Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(clean)) continue;
                    locFilter.Add(clean);
                    if (clean == "inventory")
                    {
                        locFilter.Add("equipslot");
                        locFilter.Add("creature");
                    }
                }
            }
            if (locFilter.Count == 0)
            {
                locFilter.Add("inventory");
                locFilter.Add("equipslot");
                locFilter.Add("creature");
                locFilter.Add("cargo");
                locFilter.Add("account_cargo");
                locFilter.Add("mail");
            }
            return locFilter;
        }

        private static string BuildLocKey(HashSet<string> locFilter)
        {
            var list = new List<string>(locFilter);
            list.Sort(StringComparer.Ordinal);
            return string.Join(",", list.ToArray());
        }

        private static void SortGroupList(List<GroupAcc> list, string sortProp, bool asc)
        {
            list.Sort(new GroupAccComparer(sortProp, asc ? 1 : -1));
        }

        private sealed class GroupAccComparer : IComparer<GroupAcc>
        {
            private readonly string _prop;
            private readonly int _dir;

            public GroupAccComparer(string prop, int dir)
            {
                _prop = prop;
                _dir = dir;
            }

            public int Compare(GroupAcc a, GroupAcc b)
            {
                int cmp;
                switch (_prop)
                {
                    case "account":
                        cmp = string.Compare(a.Account, b.Account, StringComparison.CurrentCultureIgnoreCase);
                        break;
                    case "name":
                        cmp = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                        break;
                    case "cno":
                        cmp = a.Cno.CompareTo(b.Cno);
                        break;
                    case "uid":
                        cmp = a.Uid.CompareTo(b.Uid);
                        break;
                    case "item_id":
                        cmp = a.ItemId.CompareTo(b.ItemId);
                        break;
                    case "item_name":
                        cmp = string.Compare(a.ItemName ?? "", b.ItemName ?? "", StringComparison.CurrentCultureIgnoreCase);
                        break;
                    default:
                        cmp = a.Qty.CompareTo(b.Qty);
                        break;
                }
                if (cmp != 0) return cmp * _dir;
                if (a.Qty != b.Qty) return b.Qty.CompareTo(a.Qty);
                int c = a.Cno.CompareTo(b.Cno);
                return c != 0 ? c : a.ItemId.CompareTo(b.ItemId);
            }
        }

        private struct HolderItemKey : IEquatable<HolderItemKey>
        {
            public readonly long HolderKey;
            public readonly int ItemId;

            public HolderItemKey(long holderKey, int itemId)
            {
                HolderKey = holderKey;
                ItemId = itemId;
            }

            public bool Equals(HolderItemKey other)
            {
                return HolderKey == other.HolderKey && ItemId == other.ItemId;
            }

            public override bool Equals(object obj)
            {
                return obj is HolderItemKey && Equals((HolderItemKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked { return (HolderKey.GetHashCode() * 397) ^ ItemId; }
            }
        }

        private sealed class GroupAcc
        {
            public int Uid;
            public int Cno;
            public int ItemId;
            public string ItemName;
            public string Account;
            public string Name;
            public long Qty;
            public readonly List<IndexedItemOccurrence> Slots = new List<IndexedItemOccurrence>();
        }
    }
}
