// DNF100CN-Perfect · FreshRoot f1a95c5ee4787c09cfabbfff4e4ba9382382cd46
using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalCompanionRoster
{
    // CN100 已导出逐技能核对表、职业表和主动技能定义。标记仅用于配招，不等于伤害或命中判定。
    [Flags]
    private enum Move
    {
        None=0, Hit=1, Quick=2, Area=4, Control=8, Summon=16,
        Close=32, Far=64, Slow=128, Ultimate=256, Shelter=512
    }

    private static Move Traits(int job, int id) => job switch
    {
        0 => id switch // 男鬼剑士
        {
            2 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            3 => Move.Shelter | Move.Slow,
            5 or 8 or 11 or 20 or 77 or 282 or 283 or 284 or 287 => Move.Hit | Move.Quick,
            9 or 22 or 263 or 293 or 294 or 298 => Move.Hit | Move.Area,
            16 or 32 or 52 or 65 or 108 => Move.Hit | Move.Quick | Move.Area,
            21 => Move.Hit | Move.Quick | Move.Control | Move.Far,
            24 or 103 => Move.Hit | Move.Area | Move.Control | Move.Close,
            31 or 58 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            34 => Move.Shelter,
            36 or 60 or 72 or 98 or 109 or 278 => Move.Hit | Move.Control,
            44 => Move.Hit | Move.Area | Move.Close,
            46 or 107 or 288 => Move.Hit | Move.Quick | Move.Control,
            50 or 57 or 67 or 75 or 291 or 292 => Move.Hit,
            62 or 68 => Move.Hit | Move.Area | Move.Control,
            64 or 82 or 111 => Move.Hit | Move.Quick | Move.Far,
            73 or 99 or 113 or 234 or 237 or 264 or 301 or 302 or 335 => Move.Hit | Move.Area | Move.Slow,
            74 or 235 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            79 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            81 or 101 or 267 or 279 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow,
            85 or 86 or 303 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            87 or 238 or 242 or 243 or 297 or 338 or 345 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            88 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            96 or 240 or 241 or 258 or 262 or 295 or 318 or 337 or 339 or 342 => Move.Hit | Move.Slow,
            97 => Move.Hit | Move.Area | Move.Close | Move.Far | Move.Slow,
            100 => Move.Hit | Move.Control | Move.Far,
            114 or 343 or 344 => Move.Hit | Move.Slow | Move.Ultimate,
            236 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            245 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            299 => Move.Hit | Move.Control | Move.Slow,
            _ => Move.None
        },
        1 => id switch // 女格斗家
        {
            1 or 13 or 17 or 46 or 54 or 80 or 84 or 109 => Move.Hit | Move.Quick,
            3 or 9 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            4 or 6 or 58 or 128 => Move.Hit | Move.Quick | Move.Area,
            5 or 81 => Move.Hit | Move.Quick | Move.Control,
            8 => Move.Shelter,
            12 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            14 or 49 => Move.Hit | Move.Control | Move.Close,
            15 => Move.Hit | Move.Area | Move.Control,
            16 or 68 or 76 or 87 or 115 => Move.Hit | Move.Area,
            18 or 83 => Move.Hit | Move.Area | Move.Control | Move.Close,
            19 => Move.Hit | Move.Area | Move.Close,
            20 => Move.Shelter | Move.Slow,
            24 or 104 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            25 or 28 or 59 or 61 or 82 or 90 or 92 or 100 or 102 or 120 => Move.Hit | Move.Area | Move.Slow,
            123 or 126 => Move.Hit | Move.Area | Move.Slow,
            26 or 48 or 64 or 67 or 114 or 121 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            47 or 95 or 110 => Move.Hit | Move.Slow,
            52 => Move.Hit | Move.Control | Move.Far,
            60 or 86 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            62 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            63 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            71 or 117 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            75 => Move.Hit | Move.Quick | Move.Control | Move.Far,
            77 or 103 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            88 or 99 or 101 or 116 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow,
            89 or 94 or 105 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            96 => Move.Hit | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            106 or 129 => Move.Hit | Move.Control,
            124 or 127 => Move.Hit | Move.Control | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        2 => id switch // 男神枪手
        {
            1 or 3 or 48 or 255 => Move.Hit | Move.Quick | Move.Area,
            2 or 4 or 7 or 35 or 363 => Move.Hit | Move.Quick | Move.Control,
            5 or 12 or 40 or 56 or 57 or 73 or 362 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            6 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            9 or 38 or 53 or 72 or 77 or 103 or 369 or 371 or 400 => Move.Hit | Move.Area | Move.Far,
            13 or 39 or 52 or 360 => Move.Hit | Move.Quick | Move.Far,
            14 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            15 or 30 or 36 or 109 or 364 => Move.Hit,
            20 or 45 or 81 or 264 or 370 or 375 => Move.Hit | Move.Area,
            27 or 28 => Move.Hit | Move.Summon | Move.Quick | Move.Area,
            29 => Move.Hit | Move.Summon | Move.Quick | Move.Far,
            43 => Move.Shelter | Move.Slow,
            47 => Move.Hit | Move.Quick | Move.Control | Move.Far,
            51 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far | Move.Slow,
            54 or 341 or 374 or 384 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            58 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Far,
            59 or 83 or 105 or 115 or 120 or 290 => Move.Hit | Move.Area | Move.Slow,
            63 => Move.Hit | Move.Summon | Move.Area | Move.Slow,
            64 or 125 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow | Move.Ultimate,
            67 or 335 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            70 => Move.Hit | Move.Control | Move.Slow | Move.Ultimate,
            71 or 268 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow,
            75 or 368 => Move.Hit | Move.Area | Move.Control | Move.Far,
            76 or 267 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            78 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            79 => Move.Hit | Move.Summon | Move.Far | Move.Slow,
            80 => Move.Hit | Move.Far,
            101 => Move.Hit | Move.Control | Move.Slow,
            102 or 104 or 123 or 258 or 337 or 372 => Move.Hit | Move.Slow,
            106 or 127 or 340 => Move.Hit | Move.Far | Move.Slow,
            107 => Move.Hit | Move.Control | Move.Far | Move.Slow,
            108 or 118 or 121 or 272 or 275 or 334 or 376 or 378 or 380 or 383 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            116 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far | Move.Slow | Move.Ultimate,
            122 or 130 or 291 or 381 => Move.Hit | Move.Slow | Move.Ultimate,
            257 or 358 or 367 => Move.Hit | Move.Quick,
            338 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        3 => id switch // 女魔法师
        {
            3 => Move.Shelter | Move.Control | Move.Close | Move.Slow,
            4 or 14 or 89 or 95 or 366 or 370 => Move.Hit | Move.Quick,
            10 or 98 or 101 or 105 or 106 or 127 or 334 or 341 => Move.Hit | Move.Area,
            11 or 17 or 18 or 26 or 39 or 50 => Move.Hit | Move.Quick | Move.Far,
            12 => Move.Hit | Move.Quick | Move.Control,
            13 or 20 or 31 or 125 => Move.Hit | Move.Quick | Move.Area,
            15 or 100 or 123 or 372 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            16 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close | Move.Far,
            21 or 22 or 23 or 24 or 76 or 79 => Move.Hit | Move.Summon | Move.Area,
            25 or 46 or 80 => Move.Hit | Move.Summon | Move.Far,
            27 or 72 or 87 or 94 or 117 or 307 or 321 or 396 => Move.Hit | Move.Area | Move.Slow,
            34 or 111 or 114 or 115 or 242 or 312 or 340 or 349 or 400 or 403 => Move.Hit | Move.Slow,
            44 or 311 => Move.Hit | Move.Summon,
            45 or 47 => Move.Hit | Move.Summon | Move.Close | Move.Far,
            49 or 99 or 333 => Move.Hit,
            55 or 168 => Move.Hit | Move.Area | Move.Control | Move.Far,
            56 => Move.Hit | Move.Shelter | Move.Area | Move.Close | Move.Far,
            57 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            58 or 104 or 113 or 304 or 348 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            59 or 68 or 344 => Move.Hit | Move.Control,
            65 or 365 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            66 => Move.Hit | Move.Far,
            69 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far | Move.Slow,
            70 or 109 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            74 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            77 => Move.Hit | Move.Summon | Move.Area | Move.Far,
            78 => Move.Hit | Move.Summon | Move.Area | Move.Control,
            82 or 96 => Move.Hit | Move.Summon | Move.Area | Move.Slow | Move.Ultimate,
            83 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            92 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            103 or 336 or 338 => Move.Hit | Move.Area | Move.Control,
            112 or 390 or 393 => Move.Hit | Move.Far | Move.Slow,
            118 => Move.Hit | Move.Summon | Move.Slow,
            119 or 120 or 121 or 122 => Move.Hit | Move.Summon | Move.Area | Move.Slow,
            245 or 305 or 314 or 398 or 401 or 406 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            313 => Move.Summon | Move.Area,
            315 => Move.Summon,
            343 or 350 or 394 or 404 or 405 => Move.Hit | Move.Slow | Move.Ultimate,
            346 => Move.Hit | Move.Control | Move.Slow,
            391 => Move.Hit | Move.Area | Move.Close | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        4 => id switch // 男圣职者
        {
            1 or 57 or 58 or 64 or 85 or 99 => Move.Hit | Move.Quick | Move.Control,
            4 or 104 or 134 or 292 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            5 or 23 or 41 or 74 or 240 => Move.Hit | Move.Area,
            8 or 77 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            11 or 38 or 50 or 76 or 111 or 118 or 136 => Move.Hit | Move.Quick | Move.Area,
            27 or 73 => Move.Hit | Move.Quick | Move.Far,
            28 => Move.Hit | Move.Area | Move.Control | Move.Far,
            30 or 31 or 33 or 35 or 43 or 56 or 61 or 63 or 100 or 106 => Move.Hit | Move.Quick,
            124 => Move.Hit | Move.Quick,
            40 => Move.Hit | Move.Area | Move.Close,
            49 or 117 or 259 or 272 => Move.Hit | Move.Area | Move.Control,
            69 => Move.Hit | Move.Summon | Move.Quick | Move.Area | Move.Control | Move.Close,
            70 => Move.Hit | Move.Summon | Move.Area | Move.Far,
            75 or 78 or 115 or 116 => Move.Hit,
            81 or 298 => Move.Hit | Move.Far | Move.Slow,
            84 or 299 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            88 or 125 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow,
            90 or 119 or 238 or 254 or 289 or 296 => Move.Hit | Move.Slow | Move.Ultimate,
            93 or 245 or 249 or 293 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            101 or 103 or 105 or 127 or 239 or 242 or 250 or 253 or 288 => Move.Hit | Move.Area | Move.Slow,
            107 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            113 => Move.Hit | Move.Far,
            128 or 133 or 198 or 241 or 261 => Move.Hit | Move.Slow,
            135 => Move.Shelter,
            248 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            255 or 295 => Move.Hit | Move.Control | Move.Slow,
            258 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            262 => Move.Hit | Move.Area | Move.Close | Move.Far | Move.Slow,
            _ => Move.None
        },
        5 => id switch // 女神枪手
        {
            1 or 3 or 48 => Move.Hit | Move.Quick | Move.Area,
            2 or 4 or 7 => Move.Hit | Move.Quick | Move.Control,
            5 or 12 or 39 or 52 => Move.Hit | Move.Quick | Move.Far,
            6 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            9 or 38 or 53 or 72 or 75 or 77 or 103 or 279 => Move.Hit | Move.Area | Move.Far,
            13 or 35 => Move.Hit | Move.Quick,
            14 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            15 or 20 or 30 or 36 or 101 or 109 => Move.Hit,
            27 or 28 => Move.Hit | Move.Summon | Move.Quick | Move.Area,
            29 => Move.Hit | Move.Summon | Move.Quick | Move.Far,
            40 or 56 or 57 or 73 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            43 => Move.Shelter | Move.Slow,
            45 or 81 => Move.Hit | Move.Area,
            47 => Move.Hit | Move.Quick | Move.Control | Move.Far,
            51 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far | Move.Slow,
            58 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Far,
            63 => Move.Hit | Move.Summon | Move.Area | Move.Slow,
            71 or 244 or 268 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow,
            76 or 234 or 267 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            78 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            79 => Move.Hit | Move.Summon,
            80 => Move.Hit | Move.Far,
            83 or 236 or 249 or 276 or 277 or 345 => Move.Hit | Move.Area | Move.Slow,
            96 or 355 => Move.Hit | Move.Slow | Move.Ultimate,
            97 or 165 or 346 or 349 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            98 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            102 or 104 or 271 => Move.Hit | Move.Slow,
            107 => Move.Hit | Move.Control | Move.Far | Move.Slow,
            108 or 253 or 273 or 278 or 351 or 354 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            233 => Move.Hit | Move.Close | Move.Slow | Move.Ultimate,
            237 or 348 => Move.Hit | Move.Far | Move.Slow,
            239 or 250 or 352 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            245 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            266 => Move.Hit | Move.Control | Move.Close | Move.Far,
            _ => Move.None
        },
        6 => id switch // 暗夜使者
        {
            1 or 16 or 41 => Move.Hit | Move.Quick | Move.Control,
            2 or 27 or 78 => Move.Hit | Move.Quick | Move.Area,
            3 or 26 or 35 or 52 or 84 or 105 or 106 or 107 or 263 or 273 => Move.Hit | Move.Quick,
            4 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            5 => Move.Hit | Move.Quick | Move.Area | Move.Close,
            6 or 31 or 87 or 91 => Move.Hit | Move.Area | Move.Control,
            7 or 39 => Move.Hit | Move.Control,
            8 or 262 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            21 or 38 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            22 or 33 or 34 or 49 or 53 or 92 or 110 => Move.Hit | Move.Area,
            23 or 86 => Move.Hit | Move.Far,
            24 => Move.Hit | Move.Quick | Move.Far,
            25 or 55 or 66 or 77 or 95 or 268 or 274 => Move.Hit | Move.Area | Move.Slow,
            36 or 94 => Move.Hit | Move.Area | Move.Far,
            37 => Move.Hit | Move.Summon | Move.Quick | Move.Far,
            40 or 70 or 75 or 113 or 116 or 119 or 124 or 126 or 234 or 278 => Move.Hit | Move.Slow,
            45 or 123 => Move.Hit | Move.Control | Move.Close,
            47 => Move.Hit | Move.Control | Move.Slow,
            51 => Move.Hit | Move.Summon | Move.Quick,
            54 => Move.Hit | Move.Quick | Move.Area | Move.Close | Move.Far,
            57 or 121 or 266 or 269 or 277 => Move.Hit | Move.Slow | Move.Ultimate,
            59 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            65 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            68 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow | Move.Ultimate,
            71 or 93 or 115 => Move.Hit | Move.Far | Move.Slow,
            72 or 272 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            74 or 265 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            76 or 271 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            89 => Move.Hit | Move.Area | Move.Control | Move.Far,
            90 or 111 or 238 => Move.Hit,
            97 or 114 or 128 or 275 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            99 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow,
            100 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far | Move.Slow,
            109 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far,
            236 => Move.Shelter,
            _ => Move.None
        },
        7 => id switch // 男格斗家
        {
            1 or 11 or 13 or 17 or 46 or 79 or 80 or 84 => Move.Hit | Move.Quick,
            3 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            4 or 6 => Move.Hit | Move.Quick | Move.Area,
            5 or 54 => Move.Hit | Move.Quick | Move.Control,
            8 => Move.Shelter,
            9 or 58 or 86 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            12 or 38 or 111 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            14 or 83 or 106 => Move.Hit,
            15 or 68 => Move.Hit | Move.Area | Move.Control,
            16 or 76 or 87 or 89 or 255 => Move.Hit | Move.Area,
            18 or 66 or 118 or 227 => Move.Hit | Move.Area | Move.Control | Move.Close,
            19 or 42 => Move.Hit | Move.Area | Move.Close,
            20 => Move.Shelter | Move.Slow,
            40 => Move.Hit | Move.Quick | Move.Area | Move.Close,
            41 or 67 or 230 or 243 or 271 or 274 or 278 or 279 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            49 or 62 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            52 => Move.Hit | Move.Control | Move.Far,
            60 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Far,
            63 or 226 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            75 => Move.Hit | Move.Quick | Move.Far,
            77 or 277 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            81 => Move.Hit | Move.Control,
            82 or 120 or 122 or 233 or 234 or 239 or 273 => Move.Hit | Move.Slow,
            88 or 224 or 225 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow,
            90 or 117 or 123 or 229 or 231 or 240 or 270 or 276 => Move.Hit | Move.Area | Move.Slow,
            105 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            119 => Move.Hit | Move.Area | Move.Far,
            121 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            124 => Move.Hit | Move.Control | Move.Slow,
            238 or 281 => Move.Hit | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        8 => id switch // 男魔法师
        {
            1 => Move.Hit | Move.Quick | Move.Control,
            2 => Move.Hit | Move.Area | Move.Far,
            3 or 5 or 6 or 8 or 21 or 72 or 74 or 111 or 116 or 118 => Move.Hit | Move.Quick,
            121 => Move.Hit | Move.Quick,
            4 => Move.Hit | Move.Area | Move.Close | Move.Far,
            9 or 14 or 29 or 32 or 97 or 99 or 104 or 120 or 122 or 124 => Move.Hit,
            10 or 23 or 73 or 117 => Move.Hit | Move.Quick | Move.Area,
            11 or 47 or 105 or 123 => Move.Hit | Move.Area,
            12 or 109 => Move.Hit | Move.Control | Move.Close,
            13 or 60 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            15 or 81 => Move.Hit | Move.Area | Move.Control | Move.Close,
            16 or 18 or 25 or 26 or 27 or 95 or 96 => Move.Hit | Move.Quick | Move.Far,
            17 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            19 => Move.Shelter | Move.Area | Move.Close,
            24 or 77 or 79 or 100 => Move.Hit | Move.Area | Move.Control,
            30 or 52 or 61 or 62 or 69 or 103 or 133 or 138 or 139 or 155 => Move.Hit | Move.Area | Move.Slow,
            158 => Move.Hit | Move.Area | Move.Slow,
            48 or 144 or 153 => Move.Hit | Move.Control | Move.Slow | Move.Ultimate,
            49 or 108 or 140 or 147 or 150 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            56 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Far | Move.Slow,
            57 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow | Move.Ultimate,
            63 or 110 or 135 or 143 => Move.Hit | Move.Control | Move.Slow,
            68 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            70 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            76 => Move.Hit | Move.Far,
            78 => Move.Hit | Move.Control | Move.Far,
            80 or 84 or 128 or 149 or 152 => Move.Hit | Move.Slow,
            82 or 127 or 136 or 156 or 159 => Move.Hit | Move.Slow | Move.Ultimate,
            85 or 142 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow,
            86 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            101 => Move.Hit | Move.Summon | Move.Quick,
            106 => Move.Hit | Move.Far | Move.Slow,
            125 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            129 => Move.Hit | Move.Summon | Move.Area,
            146 => Move.Hit | Move.Area | Move.Close | Move.Slow,
            _ => Move.None
        },
        9 => id switch // 黑暗武士
        {
            2 => Move.Hit | Move.Area | Move.Far,
            5 or 8 or 20 or 64 or 65 or 72 or 77 or 112 => Move.Hit | Move.Quick,
            9 or 57 or 108 => Move.Hit | Move.Area,
            24 or 103 => Move.Hit | Move.Area | Move.Control | Move.Close,
            31 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            44 => Move.Hit | Move.Area | Move.Close,
            46 => Move.Hit | Move.Quick | Move.Control,
            50 => Move.Hit,
            58 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            60 or 68 or 107 => Move.Hit | Move.Control,
            73 or 82 or 270 => Move.Hit | Move.Slow,
            74 or 81 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            79 => Move.Hit | Move.Control | Move.Close | Move.Slow,
            111 => Move.Hit | Move.Quick | Move.Far,
            117 => Move.Hit | Move.Quick | Move.Area,
            250 or 251 or 252 or 253 => Move.Hit | Move.Area | Move.Slow,
            255 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            271 => Move.Hit | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        10 => id switch // 缔造者
        {
            250 or 251 => Move.Hit | Move.Quick | Move.Area,
            252 => Move.Hit | Move.Control,
            253 => Move.Shelter,
            255 => Move.Hit | Move.Area,
            257 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            259 or 408 => Move.Hit | Move.Area | Move.Slow,
            261 or 276 => Move.Hit | Move.Slow | Move.Ultimate,
            265 => Move.Hit | Move.Slow,
            410 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        11 => id switch // 女鬼剑士
        {
            1 or 10 or 13 or 32 or 34 or 36 or 37 or 46 or 63 or 64 => Move.Hit | Move.Quick,
            79 or 80 or 83 or 274 => Move.Hit | Move.Quick,
            2 or 9 or 15 or 29 or 41 or 88 or 91 or 99 or 282 or 284 => Move.Hit,
            288 => Move.Hit,
            3 or 66 or 81 => Move.Hit | Move.Quick | Move.Far,
            5 or 8 or 21 or 86 => Move.Hit | Move.Quick | Move.Control,
            6 or 7 or 12 or 85 or 276 or 277 or 280 or 283 => Move.Hit | Move.Quick | Move.Area,
            11 => Move.Shelter | Move.Slow,
            18 or 51 or 89 or 92 or 102 or 286 or 287 => Move.Hit | Move.Area,
            19 or 73 or 74 or 108 or 291 or 297 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            20 or 40 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            26 or 87 => Move.Hit | Move.Area | Move.Control | Move.Close,
            27 or 28 or 45 or 59 or 93 or 109 or 113 or 114 or 117 => Move.Hit | Move.Slow,
            30 => Move.Hit | Move.Quick | Move.Area | Move.Close,
            43 => Move.Hit | Move.Control | Move.Close | Move.Far,
            47 or 68 or 70 => Move.Hit | Move.Control,
            48 or 50 or 77 or 78 or 94 or 98 or 101 or 105 or 110 or 246 => Move.Hit | Move.Area | Move.Slow,
            247 or 289 or 295 or 299 => Move.Hit | Move.Area | Move.Slow,
            54 or 100 or 149 or 150 or 151 or 152 => Move.Hit | Move.Slow | Move.Ultimate,
            61 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Far,
            67 or 292 => Move.Hit | Move.Area | Move.Control | Move.Far,
            69 => Move.Hit | Move.Area | Move.Control,
            71 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            82 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close,
            97 or 106 or 293 => Move.Hit | Move.Far | Move.Slow,
            104 => Move.Hit | Move.Control | Move.Slow | Move.Ultimate,
            112 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            248 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            275 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            279 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Close | Move.Far,
            296 => Move.Hit | Move.Control | Move.Slow,
            300 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        12 => id switch // 守护者
        {
            1 or 4 or 6 or 38 or 148 => Move.Hit | Move.Quick | Move.Control,
            2 or 3 or 5 or 7 or 20 or 28 or 109 or 110 or 112 or 113 => Move.Hit | Move.Quick,
            115 or 129 => Move.Hit | Move.Quick,
            9 or 26 or 36 or 88 or 130 => Move.Hit | Move.Quick | Move.Area,
            10 or 63 or 65 or 67 or 68 => Move.Hit | Move.Summon,
            12 or 127 => Move.Hit | Move.Quick | Move.Far,
            23 or 42 or 86 or 95 or 104 or 119 or 124 or 146 or 151 or 297 => Move.Hit | Move.Area | Move.Slow,
            300 => Move.Hit | Move.Area | Move.Slow,
            25 or 78 or 96 or 99 or 294 => Move.Hit | Move.Slow,
            27 => Move.Shelter,
            32 or 79 or 123 => Move.Hit | Move.Area | Move.Control,
            33 or 34 or 40 or 81 or 83 or 136 or 141 => Move.Hit,
            35 or 116 or 118 or 139 => Move.Hit | Move.Area,
            37 or 44 => Move.Hit | Move.Control,
            51 or 301 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            64 => Move.Hit | Move.Summon | Move.Area | Move.Control | Move.Close,
            66 => Move.Hit | Move.Summon | Move.Area | Move.Control,
            69 or 70 or 71 or 72 => Move.Hit | Move.Summon | Move.Far,
            76 or 105 or 298 => Move.Hit | Move.Slow | Move.Ultimate,
            84 or 85 or 133 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            100 or 150 or 154 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            101 or 152 or 295 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            103 => Move.Hit | Move.Far | Move.Slow,
            111 => Move.Shelter | Move.Control,
            117 => Move.Hit | Move.Area | Move.Far,
            121 or 144 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            131 => Move.Hit | Move.Summon | Move.Quick | Move.Area,
            135 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            138 => Move.Hit | Move.Far,
            142 => Move.Hit | Move.Control | Move.Slow,
            145 => Move.Hit | Move.Control | Move.Close | Move.Far | Move.Slow,
            155 => Move.Hit | Move.Control | Move.Far | Move.Slow,
            156 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            303 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            304 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        13 => id switch // 魔枪士
        {
            2 or 18 => Move.Hit | Move.Quick | Move.Close,
            3 or 22 or 75 => Move.Hit | Move.Quick | Move.Control,
            4 or 6 or 7 or 13 or 41 or 42 or 46 or 47 or 49 or 77 => Move.Hit | Move.Quick,
            5 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            10 => Move.Hit | Move.Quick | Move.Control | Move.Far,
            12 or 14 or 15 or 44 or 45 or 48 or 51 or 133 => Move.Hit,
            16 or 82 => Move.Hit | Move.Control,
            19 or 43 or 60 or 61 or 63 or 64 or 125 or 128 => Move.Hit | Move.Slow,
            20 or 83 => Move.Hit | Move.Far | Move.Slow,
            23 => Move.Hit | Move.Close | Move.Slow,
            24 or 86 or 110 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            52 => Move.Hit | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            53 or 80 or 84 => Move.Hit | Move.Area,
            54 or 108 or 109 or 113 => Move.Hit | Move.Area | Move.Slow,
            62 or 66 or 129 => Move.Hit | Move.Slow | Move.Ultimate,
            67 or 76 or 91 => Move.Hit | Move.Quick | Move.Far,
            73 or 78 or 81 => Move.Hit | Move.Far,
            74 or 98 or 99 => Move.Hit | Move.Area | Move.Control | Move.Far,
            79 => Move.Hit | Move.Area | Move.Control,
            85 or 101 or 104 or 112 or 122 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            90 or 92 or 115 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            95 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Far,
            96 or 97 or 100 => Move.Hit | Move.Area | Move.Far,
            103 or 132 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            105 or 131 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow,
            114 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow | Move.Ultimate,
            123 => Move.Hit | Move.Far | Move.Slow | Move.Ultimate,
            126 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        14 => id switch // 女圣职者
        {
            1 or 7 or 56 => Move.Hit | Move.Quick | Move.Control,
            2 or 8 or 11 or 16 or 41 => Move.Hit | Move.Quick | Move.Area,
            9 or 12 or 22 or 40 or 55 or 68 or 69 or 70 => Move.Hit | Move.Quick,
            20 or 42 => Move.Hit | Move.Quick | Move.Area | Move.Control | Move.Far,
            23 or 45 or 46 or 60 or 75 => Move.Hit | Move.Area,
            24 or 35 or 36 or 62 or 67 or 92 or 95 or 103 or 120 => Move.Hit | Move.Area | Move.Slow,
            26 or 58 or 71 => Move.Hit | Move.Area | Move.Far,
            27 or 52 or 61 => Move.Hit | Move.Area | Move.Control,
            29 or 47 or 48 or 72 or 73 or 109 => Move.Hit,
            31 or 53 or 79 or 117 => Move.Hit | Move.Control | Move.Slow,
            33 => Move.Hit | Move.Area | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            39 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            49 or 63 or 78 or 91 or 96 or 99 or 100 or 104 or 114 => Move.Hit | Move.Slow,
            51 or 64 or 97 or 112 or 121 => Move.Hit | Move.Slow | Move.Ultimate,
            54 or 59 => Move.Hit | Move.Far,
            66 => Move.Hit | Move.Area | Move.Control | Move.Far,
            74 => Move.Hit | Move.Control | Move.Close,
            76 or 111 => Move.Hit | Move.Far | Move.Slow,
            89 => Move.Hit | Move.Control,
            93 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow | Move.Ultimate,
            101 or 118 => Move.Hit | Move.Control | Move.Slow | Move.Ultimate,
            105 => Move.Hit | Move.Control | Move.Close | Move.Slow | Move.Ultimate,
            108 or 115 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        15 => id switch // 枪剑士
        {
            1 or 52 or 85 => Move.Hit | Move.Quick | Move.Control,
            2 or 3 or 6 or 43 or 53 or 58 or 59 or 65 or 66 or 82 => Move.Hit | Move.Quick,
            5 or 7 => Move.Hit | Move.Quick | Move.Area,
            8 or 9 or 29 or 31 or 67 or 69 => Move.Hit | Move.Area,
            11 => Move.Hit | Move.Area | Move.Control | Move.Far | Move.Slow,
            12 or 34 or 40 or 78 or 94 or 103 or 106 or 112 => Move.Hit | Move.Area | Move.Slow | Move.Ultimate,
            13 or 16 or 76 or 102 or 108 => Move.Hit | Move.Area | Move.Slow,
            14 or 15 or 39 or 70 or 77 or 92 or 96 or 98 or 105 => Move.Hit | Move.Slow,
            17 => Move.Hit | Move.Slow | Move.Ultimate,
            18 or 51 => Move.Hit | Move.Quick | Move.Area | Move.Control,
            23 => Move.Hit | Move.Quick | Move.Control | Move.Far,
            25 => Move.Hit | Move.Quick | Move.Area | Move.Far,
            26 or 35 or 91 => Move.Hit | Move.Area | Move.Control,
            28 or 30 or 83 or 90 or 95 => Move.Hit | Move.Area | Move.Control | Move.Far,
            32 => Move.Hit | Move.Area | Move.Close | Move.Far | Move.Slow,
            36 => Move.Hit | Move.Far | Move.Slow,
            38 or 74 => Move.Hit | Move.Area | Move.Control | Move.Slow,
            44 or 68 => Move.Hit | Move.Area | Move.Far,
            48 or 50 or 86 => Move.Hit | Move.Quick | Move.Far,
            54 => Move.Hit | Move.Shelter | Move.Area | Move.Far,
            60 or 63 => Move.Hit | Move.Quick | Move.Close,
            61 => Move.Hit | Move.Quick | Move.Control | Move.Close,
            72 => Move.Hit | Move.Control | Move.Slow | Move.Ultimate,
            73 => Move.Hit | Move.Control,
            87 or 89 => Move.Hit,
            99 or 111 => Move.Hit | Move.Area | Move.Far | Move.Slow,
            100 => Move.Hit | Move.Area | Move.Control | Move.Slow | Move.Ultimate,
            109 => Move.Hit | Move.Area | Move.Far | Move.Slow | Move.Ultimate,
            _ => Move.None
        },
        _ => Move.None
    };

    // 同版 skill/*.skl 的队友效果。branch 仅为 grow 低四位，觉醒、等级和已学技能由调用方判定。
    // 只描述技能具备的能力。条件触发、蓄气、目标、冷却和是否施放均由原生战斗处理。
    private static Aid SupportKind(int job, int branch, int id) => (job, branch, id) switch
    {
        // 男鬼剑士。鬼泣的卡赞改为自身被动，剑影无此技能。
        (0, 0 or 1 or 3 or 4, 25) => Aid.Buff,             // 刀魂之卡赞
        (0, 4, 52) => Aid.Buff | Aid.Attack,                // 杀意波动

        // 气功师。男、女龙虎啸的作用对象不同。
        (1, 1, 25) => Aid.Heal | Aid.Attack,                // 奇袭幻影，接触爆炸
        (1, 1, 30 or 36) => Aid.Buff,                       // 光之兵刃、烈日气息
        (1 or 7, 1, 42) => Aid.Guard,                       // 念气罩
        (1, 1, 79) => Aid.Guard | Aid.Buff,                 // 念兽：龙虎啸，进图自动生效
        (1, 1, 100) => Aid.Cleanse | Aid.Buff | Aid.Attack, // 狂狮怒吼
        (2 or 5, 3, 43) => Aid.Guard | Aid.Buff,            // 机械师，伪装

        // 女魔法师。替身草人要受击或倒地且队员拾取，鞭挞仅召唤师有友军效果。
        (3, >= 0 and <= 5, 3) => Aid.Buff,                 // 替身草人
        (3, 1, 56) => Aid.Guard | Aid.Attack,              // 冰墙
        (3, 2, 20) => Aid.Buff | Aid.Attack,               // 鞭挞
        (3, 2, 22) => Aid.Heal | Aid.Attack,               // 冰奈斯，周期治疗
        (3, 2, 313) => Aid.Buff,                           // 融合精灵海伊伦
        (3, 5, 330) => Aid.Guard | Aid.Buff,               // 小魔女的偏爱
        (3, 5, 332 or 337) => Aid.Buff | Aid.Attack,       // 火热的爱意、死命召唤
        (3, 5, 335) => Aid.Buff,                           // 禁忌诅咒
        (3, 5, 339 or 367) => Aid.Heal | Aid.Cleanse,      // 爱之急救、细心缝补
        (3, 5, 341) => Aid.Guard | Aid.Attack,             // 林中小屋，需进入
        (3, 5, 343 or 404) => Aid.Buff | Aid.Attack,       // 开幕、终幕人偶剧场
        (3, 5, 345) => Aid.Revive,                         // 永恒的占据
        (3, 5, 349) => Aid.Buff | Aid.Attack,              // 咆哮吧！疯疯熊，延长诅咒和偏爱

        // 男圣职者。圣骑士按未学习圣灵之槌的辅助形态标注。
        (4, >= 0 and <= 4, 51) => Aid.Heal,                // 缓慢愈合
        (4, >= 0 and <= 4, 52) => Aid.Cleanse,             // 净化
        (4, 1, 19 or 45 or 84) => Aid.Buff,                // 天籁之音、荣誉祝福、天启之珠
        (4, 1, 20) => Aid.Guard | Aid.Buff,                // 守护徽章
        (4, 1, 21) => Aid.Heal | Aid.Guard | Aid.Buff,     // 生命源泉，给生者预施
        (4, 1, 22) => Aid.Guard,                           // 圣光守护
        (4, 1, 23 or 107) => Aid.Buff | Aid.Attack,        // 光之复仇、圣光十字
        (4, 1, 26) => Aid.Heal | Aid.Guard,                // 圣愈之风
        (4, 1, 27) => Aid.Guard | Aid.Attack,              // 圣光沁盾
        (4, 1, 239) => Aid.Heal | Aid.Cleanse | Aid.Attack, // 圣佑结界
        (4, 1, 240) => Aid.Guard | Aid.Buff | Aid.Attack,  // 神圣之光
        (4, 1, 288 or 289) => Aid.Buff | Aid.Attack,       // 神罚之锤：天怒、生命礼赞：神威
        (4, 3, 69) => Aid.Buff,                            // 式神：玄武
        (4, 3, 70) => Aid.Buff | Aid.Attack,               // 式神：白虎

        (6, >= 0 and <= 4, 22) => Aid.Guard | Aid.Buff | Aid.Attack, // 骨盾
        (11, 2, 69) => Aid.Guard | Aid.Attack,             // 魔镜幻影阵
        (12, 1, 35) => Aid.Guard | Aid.Attack,             // 铁壁推进
        (12, 3, 122) => Aid.Guard | Aid.Heal,              // 神光庇护，治疗需注入天使光翼
        (12, 3, 152) => Aid.Heal | Aid.Attack,             // 神圣意志：大天使降临

        // 女圣职者。未转职和其余转职的治愈祈祷只治疗自身。
        (14, >= 0 and <= 4, 6) => Aid.Cleanse,             // 净化
        (14, 1, 3) => Aid.Heal,                            // 治愈祈祷
        (14, 1, 14 or 28) => Aid.Buff,                     // 勇气祝福、神之教诲
        (14, 1, 21) => Aid.Guard | Aid.Buff,               // 守护祝福
        (14, 1, 23 or 91) => Aid.Guard | Aid.Buff | Aid.Attack, // 圣光守护、圣佑之阵
        (14, 1, 24 or 31 or 36) => Aid.Buff | Aid.Attack,  // 勇气圣歌、神光十字、圣洁之翼
        (14, 1, 30) => Aid.Revive,                         // 复苏之光
        (14, 1, 32) => Aid.Heal | Aid.Cleanse,             // 新生圣歌
        (14, 1, 33 or 121) => Aid.Buff | Aid.Attack,       // 圣光天启、祈愿·天使赞歌
        (14, 1, 92) => Aid.Heal | Aid.Attack,              // 圣光普照
        (14, 1, 120) => Aid.Buff | Aid.Attack,             // 圣言十字，强化圣歌和圣佑之阵
        (14, 3, 64) => Aid.Buff | Aid.Attack,              // 神谕：神龙雷雨祭，技能 Lv3 起

        (15, >= 0 and <= 4, 54) => Aid.Guard | Aid.Attack, // 源能护盾
        (15, 1, 62) => Aid.Buff,                           // 战术指示
        _ => Aid.None
    };


    private static bool BoostSkill(int job,int branch,ushort skill) => (job,branch) switch
    {
        (0,1) => skill is 38,
        (0,2) => skill is 18,
        (0,3) => skill is 40,
        (0,4) => skill is 52,
        (0,5) => skill is 290,
        (1,1) => skill is 30,
        (1,2) => skill is 37,
        (1,3) => skill is 38,
        (1,4) => skill is 50,
        (2,1) => skill is 60,
        (2,2) => skill is 62,
        (2,3) => skill is 46,
        (2,4) => skill is 261,
        (2,5) => skill is 365,
        (3,1) => skill is 29,
        (3,2) => skill is 81,
        (3,3) => skill is 306,
        (3,4) => skill is 41,
        (3,5) => skill is 335,
        (4,1) => skill is 45 or 258,
        (4,2) => skill is 35,
        (4,3) => skill is 47 or 48,
        (4,4) => skill is 131,
        (5,1) => skill is 60,
        (5,2) => skill is 62,
        (5,3) => skill is 46,
        (5,4) => skill is 261,
        (6,1) => skill is 235,
        (6,2) => skill is 50,
        (6,3) => skill is 85,
        (6,4) => skill is 101,
        (7,1) => skill is 36,
        (7,2) => skill is 37,
        (7,3) => skill is 43,
        (7,4) => skill is 50,
        (8,1) => skill is 28,
        (8,2) => skill is 31,
        (8,3) => skill is 119,
        (8,4) => skill is 75,
        (8,5) => skill is 98,
        (9,0) => skill is 262,
        (10,0) => skill is 267,
        (11,1) => skill is 14,
        (11,2) => skill is 76,
        (11,3) => skill is 32,
        (11,4) => skill is 84,
        (11,5) => skill is 281,
        (12,1) => skill is 41,
        (12,2) => skill is 80,
        (12,3) => skill is 114,
        (12,4) => skill is 137,
        (13,1) => skill is 56,
        (13,2) => skill is 11,
        (13,3) => skill is 72,
        (13,4) => skill is 94,
        (14,1) => skill is 14,
        (14,2) => skill is 44,
        (14,3) => skill is 57,
        (14,4) => skill is 82,
        (15,1) => skill is 62,
        (15,2) => skill is 46,
        (15,3) => skill is 24,
        (15,4) => skill is 88,
        _=>false
    };
}
