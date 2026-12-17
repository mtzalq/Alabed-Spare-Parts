# المعمارية

## الصورة العامة

العابد لقطع الغيار تطبيق Windows سطح مكتب لمحل واحد ومستخدم واحد. الواجهة عربية RTL، والعمل الأساسي بالكيبورد، والبيانات في ملف SQLite محلي. لا يوجد سيرفر ولا مزامنة ولا تسجيل دخول في النسخة الحالية.

```text
WPF Views (XAML)
    ↓ bindings/commands
Presentation.Core ViewModels
    ↓ gateway interfaces
Composition Scoped*Gateway  (scope جديد لكل عملية)
    ↓
Application Services
    ↓ ports
Infrastructure Repositories + EF Core
    ↓
SQLite

Domain: كيانات وقيم وقواعد نقية تستخدمها الطبقات الأعلى
Printing: نماذج QuestPDF من بيانات مجهزة مسبقًا
```

## المشاريع

| المشروع | الإطار | المسؤولية |
|---|---|---|
| `Alabed.Domain` | `net10.0` | `Money` و`Quantity` والكيانات و`StockLedger` و`InvoicePricing` والبحث العربي |
| `Alabed.Application` | `net10.0` | خدمات البيع والشراء والمرتجعات والدفع والتقارير والمخزون، والـ ports والـ DTOs |
| `Alabed.Infrastructure` | `net10.0` | `AlabedDbContext` والـ configurations والـ repositories وترقيات schema والتريجرز والبذر |
| `Alabed.Composition` | `net10.0` | `AppHost` وجذر DI والـ gateways والنسخ الاحتياطي والتدريب والحفظ التلقائي |
| `Alabed.Presentation.Core` | `net10.0` | ViewModels والتنقل واختصارات الكيبورد ومنطق الشاشات من دون WPF |
| `Alabed.Presentation` | `net10.0-windows` | WinExe وXAML والثيمات وWindows printing والملفات المنتقاة |
| `Alabed.Printing` | `net10.0` | فواتير وسندات وتحويلات وجداول QuestPDF والتفقيط ومعالجة bidi |
| `Alabed.Grid.Core` | `net10.0` | استعلام وتخطيط وحسابات الجداول ومقاسات الطباعة |
| `Alabed.Grid.Presentation` | `net10.0` | إدخال سريع وتنقل داخل جداول الفواتير |
| `tests/*` | `net10.0` | Domain وInfrastructure وPresentation.Core وPrinting، ومشروع Application فارغ حاليًا |

إصدارات الحزم مركزية في `Directory.Packages.props`، والإعدادات المشتركة في `Directory.Build.props`.

## بدء التشغيل

1. `Alabed.Presentation/App.xaml.cs` يمنع تشغيل نسختين بـ mutex.
2. يختار قاعدة المحل أو التدريب حسب `--training`.
3. يبني `AppHost` مع `ValidateScopes` و`ValidateOnBuild`.
4. `InitializeDatabaseAsync` يفحص القاعدة، ينشئها عند الحاجة، يفعّل WAL، يطبق تريجرز المستندات المرحّلة، ثم يرقّي schema.
5. يبذر البيانات الأساسية فقط: طريقة دفع نقدي، تصنيفات مصروفات، عميل نقدي، ومخزن رئيسي.
6. بيانات العينة لا تدخل قاعدة المحل الحقيقية؛ تُستخدم في التدريب أو عند تمرير ملف صراحة في الاختبارات.
7. أول تشغيل يعرض معالج إعداد المحل والورق والطابعة ومجلد النسخ، ثم يعرض استيراد الأصناف إذا كانت القائمة فارغة.
8. عند الإغلاق تُحفظ المسودات تلقائيًا أولًا، ثم تُعمل نسخة احتياطية خارج وضع التدريب.

## مسار عملية نموذجية: ترحيل فاتورة بيع

1. `SalesInvoiceView` ترتبط بـ `SalesInvoiceViewModel`.
2. الـ ViewModel ينادي `ISalesInvoiceGateway`.
3. `ScopedSalesInvoiceGateway` يفتح DI scope جديدًا ويحوّل قيم الواجهة إلى مدخلات خدمة.
4. `SalesInvoiceService` يتحقق من الأسطر والعميل وحد الائتمان والمخزون والتكلفة.
5. عند الترحيل يُؤخذ رقم المستند، تُكتب حركات مخزون مختومة بالتكلفة، ويُسجل أثر التدقيق.
6. إذا وُجد مبلغ مدفوع بطريقة دفع صريحة، يُنشأ سند قبض وتخصيصه؛ «المستلم» وحده ليس بديلًا عن سند.
7. ترجع التحذيرات غير المانعة إلى الشاشة، مثل البيع تحت التكلفة أو تجاوز حد الائتمان.

## الأنماط المهمة

- **Ports and adapters:** الخدمات تعتمد على واجهات في `Alabed.Application/Abstractions/Ports.cs`.
- **Gateway لكل شاشة:** يمنع تسريب كيانات Domain إلى الواجهة؛ الواجهة تتعامل غالبًا بـ decimal جنيه ونصوص مجهزة.
- **Unit of Work:** الحفظ في نهاية العملية، خصوصًا الترحيل والإلغاء والتعديل.
- **Ledger replay:** رصيد وتكلفة المخزون يُحسبان من الحركات، لا من عمود رصيد مخزن.
- **Immutable revisions:** تعديل المستند المرحّل يترك مراجعة محفوظة وسببًا، وتريجرز تمنع تعديل المراجعات أو حذفها.
- **Keyboard-first:** تنقل سفلي وAlt+1..8 واختصارات F1..F12 حسب الشاشة.
- **Skins:** خمسة ملفات tokens حاليًا: Modern وDaftar وJeans وZogag وKohly، والتبديل فوري عبر `SkinManager`.

## الطباعة

المسار واحد:

```text
ViewModel/Gateway يجهز نموذجًا نصيًا
→ Alabed.Printing يبني QuestPDF
→ صفحات PNG
→ WPF FixedDocument
→ معاينة أو PrintDialog أو الطابعة الافتراضية
```

المقاسات A4 وA5 و80mm. رول 80mm مقاس ورق فقط؛ لا يوجد ESC/POS. خط Cairo مضمّن للطباعة، وفي هذه النسخة النظيفة أصبحت ثيمات WPF تشير إليه بـ pack URI بدل افتراض تثبيته على الجهاز. ما زال الإثبات البصري على Windows مطلوبًا.

## النسخ الاحتياطي والاسترجاع

- نسخ SQLite online عند الإغلاق مع فحص سلامة.
- الاحتفاظ بآخر 30 نسخة افتراضيًا.
- الاسترجاع يرفض ملفًا غير صالح أو schema أحدث، ويعمل نسخة أمان قبل الاستبدال.
- لا يوجد تشفير أو جدولة أو نسخ سحابي.

## حدود معروفة

- `Composition` يعرف Application وInfrastructure وPresentation.Core؛ هو جذر تركيب عملي، لا طبقة نقية.
- بعض الملفات كبيرة جدًا، خصوصًا `ReportsService` وViewModels الفواتير و`SchemaUpgrades` و`Repositories`.
- لا توجد EF Migrations؛ الترقية سلم يدوي idempotent.
- لا يوجد logging إنتاجي منظم أو CI داخل النسخة.
- مشروع `Alabed.Application.Tests` فارغ؛ تغطية الخدمات تأتي أساسًا من Infrastructure tests على SQLite حقيقي.
