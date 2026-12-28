<p align="center"><img src="assets/icons/logo.png" width="112" alt="Minbar"></p>

# Minbar — منبر

استوديو صوت لمجالس العزاء واللطميات على أجهزة ماك (Apple Silicon). فيه كل أدوات برنامج [Nota](https://github.com/nota-daw/nota) المفتوح المصدر، ومعها قائمة **Majlis** لأعمال المجالس.

An audio studio for Husseini majalis on Apple Silicon Macs: everything in [Nota](https://github.com/nota-daw/nota) 0.64.1, plus a **Majlis** menu.

**التنزيل:** [آخر إصدار](https://github.com/almadhoob2026/minbar/releases/latest) — الملف المنتهي بـ `arm64.dmg`

## قائمة Majlis

| الأداة | عملها |
|---|---|
| 0 Line up recordings | يطابق التسجيلات على التايم لاين بسماع المشترك بينها، أينما أفلتّها |
| 1 Latmiya | تسمع التسجيلين، وتميّز الرادود من الجمهور، وتجهّز المؤثرات، وتوازن اللطم |
| 2 Balance slaps | ضبط أدق لمستوى اللطم بعد التشغيل |
| 3 Voice style | طابع خطيب، أو نعي بصدى واسع، أو رادود، أو تعليق تعليمي بلا صدى |
| 4 Loudness for publishing | الجهارة المناسبة لإنستغرام أو يوتيوب أو البودكاست |
| 5 Phone speaker check | محاكاة سماعة الجوال |
| 6 YouTube chapters | فصول المجلس بأوقاتها، جاهزة للنسخ |
| 7 Remove noise | إزالة الضجيج، تلقائيًا أو من عينة |
| 8 Echo at verse ends | الصدى يظهر في آخر كلمة من البيت ويخفت أثناء الكلام |
| 9 EffeTune effects | يضع أحد مؤثرات EffeTune على المسار بإعداد جاهز |
| Compare with the original (A/B) | يبدّل بين التسجيل الأصلي والنتيجة أثناء السماع، بالجهارة نفسها |
| Process several files | يعالج عدة تسجيلات صوتية دفعة واحدة، ويحفظ كلًّا منها ملفًا جديدًا |

## مؤثرات EffeTune

**Dattorro Plate Reverb** و**FDN Reverb** و**RS Reverb** و**Echo Delay**، بكل أزرارها، منقولة من [EffeTune](https://github.com/Frieve-A/effetune) (Yoshiyuki Kobayashi, MIT). تجدها أيضًا في المتصفح الجانبي ضمن الأجهزة المحفوظة. Minbar changes one thing: with 5, 6 or 7 lines, EffeTune's FDN can grow without end; here those settings use a mix that always dies away.

## التثبيت

1. افتح الملف واسحب **Minbar** إلى **Applications**.
2. عند أول تشغيل سيمنعه النظام لأنه غير موقّع من Apple. افتح **System Settings ← Privacy & Security** واضغط **Open Anyway**.

## البناء

الدفع إلى `main` يبني النسخة على GitHub Actions (`.github/workflows/minbar.yml`)، وينشر إصدارًا جديدًا إذا تغيّر رقم الملف `VERSION`. للبناء على جهازك: `scripts/package-dmg.sh arm64` (يتطلب macOS 26 وXcode 26).

## الترخيص

[AGPL-3.0](LICENSE). Minbar is a modified version of Nota (December 2026), © 2026 Nota DAW Team and contributors; see [AUTHORS](AUTHORS), [LICENSES](LICENSES/) and [the original README](docs/NOTA-README.md). It is not affiliated with or endorsed by the Nota project.
