# البناء والاختبار والتشغيل

## المتطلبات

- .NET SDK 10.
- Windows x64 لتشغيل WPF واختبار الطباعة.
- Linux يكفي لبناء الحل وتشغيل الاختبارات غير المرئية بسبب `EnableWindowsTargeting=true`.

`global.json` يطلب SDK 10.0.100 أو أحدث feature band متوافق.

## أوامر أساسية

```powershell
dotnet restore Alabed.slnx
dotnet build Alabed.slnx -c Release
dotnet test Alabed.slnx -c Release
```

تشغيل منفصل عند الحاجة:

```powershell
dotnet test tests/Alabed.Domain.Tests -c Release
dotnet test tests/Alabed.Infrastructure.Tests -c Release
dotnet test tests/Alabed.Presentation.Core.Tests -c Release
dotnet test tests/Alabed.Printing.Tests -c Release
```

مشروع `Alabed.Application.Tests` موجود في الحل لكنه فارغ؛ لا تعتبره تغطية لخدمات Application.

## تشغيل التطبيق

على Windows:

```powershell
dotnet run --project Alabed.Presentation -c Release
```

تدريب:

```powershell
dotnet run --project Alabed.Presentation -c Release -- --training
dotnet run --project Alabed.Presentation -c Release -- --training --fresh-training
```

بيانات التدريب تستخدم `assets/sample-items.txt` الاصطناعي. قاعدة المحل الحقيقية لا تُبذر بأصناف العينة.

## نشر Windows

أمر مقترح لنسخة x64 ذاتية الاحتواء:

```powershell
dotnet publish Alabed.Presentation -c Release -r win-x64 --self-contained true
```

وأمر framework-dependent:

```powershell
dotnet publish Alabed.Presentation -c Release -r win-x64 --self-contained false
```

الثانية تحتاج .NET Desktop Runtime 10 x64 على جهاز التشغيل. لم تُثبت أي حزمة نشر من النسخة النظيفة على جهاز Windows نظيف بعد، فلا تعتبر الأمر بوابة إصدار مغلقة.

## بوابة Windows اليدوية

- [ ] فتح التطبيق من دون Cairo مثبّت على الجهاز.
- [ ] معالج أول تشغيل وإدخال بيانات المحل.
- [ ] وضع تدريب ومسحه وإعادة إنشائه.
- [ ] فاتورة بيع 20 سطرًا بالكيبورد فقط.
- [ ] فاتورة شراء ومرتجع وسند قبض/صرف.
- [ ] تعديل فاتورة مرحّلة ومراجعة السجل.
- [ ] بحث عربي وباركود واستيراد ملف أصناف.
- [ ] طباعة A4 وA5 و80mm ومعاينة وطباعة صامتة.
- [ ] إغلاق ونسخ احتياطي واسترجاع على نسخة تجريبية.
- [ ] فحص 100% و125% و150% وRTL والتركيز والاختصارات.
- [ ] فتح نسخة ثانية والتأكد من منع التكرار.
- [ ] قاعدة مقفولة/تالفة تظهر رسالة عربية ولا تُستبدل بصمت.

## قواعد الاختبار

- تغيير حسابات أو مخزون أو مرتجعات أو تعديل مرحّل يحتاج اختبار خدمة على SQLite.
- تغيير schema يحتاج اختبار قاعدة جديدة وترقية قاعدة أقدم.
- تغيير XAML يحتاج فحص Windows بصريًا؛ نجاح البناء وحده لا يكفي.
- لا تستخدم قاعدة محل حقيقية في اختبار ترقية أو استرجاع؛ اعمل على نسخة.
- سجّل عدد الاختبارات والتحذيرات من التشغيل الفعلي، لا من وثائق قديمة.
