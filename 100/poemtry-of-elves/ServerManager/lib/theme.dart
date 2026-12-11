// v2 设计稿样式（与 WinForms 版 UiStyle 同款色值）：
// 浅色简洁现代风，白底 #FFFFFF、页面底 #F4F6F9、主蓝 #2563EB、
// 文字 #1F2937、次要文字 #6B7280、边框 #E5E7EB、
// 成功绿 #16A34A、危险红 #DC2626、警告橙 #D97706、浅蓝底 #DBEAFE。
import 'package:flutter/material.dart';

class AppColors {
  static const pageBg = Color(0xFFF4F6F9);
  static const cardBg = Colors.white;
  static const border = Color(0xFFE5E7EB);
  static const accent = Color(0xFF2563EB);
  static const accentDark = Color(0xFF1D4ED8);
  static const accentSoft = Color(0xFFDBEAFE);
  static const text = Color(0xFF1F2937);
  static const muted = Color(0xFF6B7280);
  static const success = Color(0xFF16A34A);
  static const danger = Color(0xFFDC2626);
  static const warning = Color(0xFFD97706);
}

ThemeData appTheme() {
  return ThemeData(
    useMaterial3: true,
    scaffoldBackgroundColor: AppColors.pageBg,
    colorScheme: const ColorScheme.light(
      primary: AppColors.accent,
      surface: AppColors.cardBg,
      onSurface: AppColors.text,
      error: AppColors.danger,
    ),
    fontFamilyFallback: const ['Microsoft YaHei', 'SimSun', 'sans-serif'],
    appBarTheme: const AppBarTheme(
      backgroundColor: Colors.white,
      foregroundColor: AppColors.text,
      elevation: 0,
    ),
    cardTheme: const CardThemeData(
      color: AppColors.cardBg,
      elevation: 0,
      margin: EdgeInsets.zero,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.all(Radius.circular(10)),
        side: BorderSide(color: AppColors.border),
      ),
    ),
    inputDecorationTheme: const InputDecorationTheme(
      border: OutlineInputBorder(
        borderSide: BorderSide(color: AppColors.border),
      ),
      enabledBorder: OutlineInputBorder(
        borderSide: BorderSide(color: AppColors.border),
      ),
      focusedBorder: OutlineInputBorder(
        borderSide: BorderSide(color: AppColors.accent),
      ),
      contentPadding: EdgeInsets.symmetric(horizontal: 10, vertical: 8),
      isDense: true,
    ),
    textTheme: const TextTheme(
      titleLarge: TextStyle(
        fontSize: 20,
        fontWeight: FontWeight.bold,
        color: AppColors.text,
      ),
      titleMedium: TextStyle(
        fontSize: 15,
        fontWeight: FontWeight.bold,
        color: AppColors.text,
      ),
      bodyMedium: TextStyle(fontSize: 14, color: AppColors.text),
      bodySmall: TextStyle(fontSize: 12.5, color: AppColors.muted),
    ),
  );
}
