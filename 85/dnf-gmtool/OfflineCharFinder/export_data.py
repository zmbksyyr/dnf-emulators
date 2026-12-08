# -*- coding: utf-8 -*-
import gzip
import json
import os
import pymysql

DB_HOST = "192.168.200.131"
DB_USER = "game"
DB_PASS = "123456"
DB_PORT = 3306

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
JOB_DICT_PATH = os.path.abspath(os.path.join(BASE_DIR, "..", "config", "jobDict.json"))
OUT_GZ_PATH = os.path.join(BASE_DIR, "chars_data.tsv.gz")


def _to_mysql_latin1_bytes(s):
    out = bytearray()
    for ch in s:
        code = ord(ch)
        if code <= 0xFF:
            out.append(code)
        else:
            b = ch.encode("cp1252")
            out.extend(b)
    return bytes(out)


def decode_dnf_text(val):
    if val is None:
        return ""
    if isinstance(val, bytes):
        try:
            s = val.decode("utf-8")
            try:
                raw = _to_mysql_latin1_bytes(s)
                fixed = raw.decode("utf-8")
                return fixed
            except Exception:
                return s
        except Exception:
            pass
        for enc in ("gbk", "cp949", "latin1"):
            try:
                return val.decode(enc)
            except Exception:
                pass
        return val.decode("utf-8", errors="replace")
    return str(val)


def mask_account(acc):
    acc = (acc or "").strip()
    n = len(acc)
    if n == 0:
        return ""
    if n <= 2:
        return acc[0] + "*"
    if n <= 4:
        return acc[0] + "**" + acc[-1]
    if n <= 8:
        return acc[:2] + "****" + acc[-2:]
    # 例如 yqlqa99782273 (13位) -> yqlqa****273
    return acc[:5] + "****" + acc[-3:]


def fmt_dt(val):
    if val is None:
        return ""
    if isinstance(val, bytes):
        s = val.decode("ascii", errors="ignore")
    else:
        s = str(val)
    if s.startswith("0000-00-00") or s.startswith("0001-01-01"):
        return ""
    return s[:19]


def load_job_dict():
    if not os.path.exists(JOB_DICT_PATH):
        return {}
    with open(JOB_DICT_PATH, "r", encoding="utf-8") as f:
        return json.load(f)


def get_job_name(job_dict, job, grow_type):
    j = str(job)
    g = str(grow_type)
    sub = job_dict.get(j)
    if isinstance(sub, dict):
        name = sub.get(g) or sub.get("0")
        if name:
            return name.strip()
    return f"职业{job}-{grow_type}"


def clean_field(s):
    return s.replace("\t", " ").replace("\r", " ").replace("\n", " ").strip()


def main():
    job_dict = load_job_dict()
    conn = pymysql.connect(
        host=DB_HOST,
        port=DB_PORT,
        user=DB_USER,
        password=DB_PASS,
        use_unicode=False,
        connect_timeout=10,
    )
    try:
        cur = conn.cursor()
        sql = """
            SELECT
                CAST(c.charac_name AS BINARY),
                c.job,
                c.grow_type,
                c.lev,
                CAST(a.accountname AS BINARY),
                c.create_time,
                c.last_play_time
            FROM taiwan_cain.charac_info c
            LEFT JOIN d_taiwan.accounts a ON c.m_id = a.UID
            WHERE c.delete_flag = 0
            ORDER BY c.lev DESC, c.last_play_time DESC
        """
        cur.execute(sql)
        rows = cur.fetchall()
    finally:
        conn.close()

    count = 0
    with gzip.open(OUT_GZ_PATH, "wt", encoding="utf-8", newline="\n") as gz:
        for r in rows:
            char_name = clean_field(decode_dnf_text(r[0]))
            job_name = clean_field(get_job_name(job_dict, r[1], r[2]))
            lev = str(int(r[3]) if r[3] is not None else 0)
            raw_acc = clean_field(decode_dnf_text(r[4]))
            masked_acc = mask_account(raw_acc)
            create_time = fmt_dt(r[5])
            last_play = fmt_dt(r[6])
            gz.write(f"{char_name}\t{job_name}\t{lev}\t{masked_acc}\t{create_time}\t{last_play}\n")
            count += 1

    size_kb = os.path.getsize(OUT_GZ_PATH) / 1024.0
    print(f"Exported {count} characters to {OUT_GZ_PATH} ({size_kb:.1f} KB)")


if __name__ == "__main__":
    main()
