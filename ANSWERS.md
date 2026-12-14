# חלק א׳

## 1. ארכיטקטורה ואמינות

ה-API בודק שהאירוע תקין ושומר אותו בטבלת Events, ובאותה טרנזקציה גם שורה בטבלת Outbox. על EventId יש unique, כך שאם אותו אירוע מגיע שוב ה-insert נכשל, ואני מחזירה 200 בלי לפרסם כלום.
את הפרסום ל-RabbitMQ לא הייתי עושה ישר מה-API, כי אם השמירה מצליחה והפרסום נכשל האירוע הולך לאיבוד. במקום זה תהליך נפרד קורא מה-Outbox את מה שעוד לא נשלח, מפרסם עם publisher confirms ומסמן כנשלח רק אחרי אישור. אם נכשל, פשוט ינסה שוב.
RabbitMQ יכול למסור הודעה יותר מפעם אחת, אז גם ה-Worker צריך להגן על עצמו: הוא רושם את ה-EventId בטבלת ProcessedEvents (גם עם unique) באותה טרנזקציה של עדכון הפנייה, ועושה ack רק אחרי commit. אם האירוע כבר עובד, הוא מדלג ועושה ack.
עדכון סטטוס הייתי מחילה רק אם occurredAt חדש מה-UpdatedAt של הפנייה, כדי שאירוע ישן שהגיע באיחור לא ידרוס מצב חדש יותר.
בכשל: retry עם backoff, ואחרי כמה ניסיונות להעביר ל-DLQ כדי שהודעה בעייתית לא תתקע את התור.
ללוגים: structured logging עם eventId, ticketId ו-correlationId שעובר ב-headers של ההודעה, הכול נשלח ל-Elasticsearch ואפשר לחפש eventId ולראות את כל הדרך שלו. בנוסף שאילתה שמשווה בין Events ל-ProcessedEvents תמצא אירועים שנתקעו באמצע.

## 2. Oracle SQL

```sql
SELECT TicketId, CustomerId, Subject, Status, UpdatedAt
FROM Tickets
WHERE CustomerId = :customerId
ORDER BY UpdatedAt DESC, TicketId DESC
FETCH FIRST 10 ROWS ONLY;
```

```sql
CREATE INDEX IX_Tickets_Customer_Updated
ON Tickets (CustomerId, UpdatedAt DESC, TicketId DESC);
```

קודם CustomerId כי מסננים עליו בשוויון, ואחריו UpdatedAt כי ממיינים לפיו. ככה Oracle ניגש רק לפניות של הלקוח, מקבל אותן כבר ממוינות ועוצר אחרי 10, בלי למיין את כל הפניות שלו.
הוספתי TicketId למיון כדי שאם לשתי פניות יש אותו זמן עדכון התוצאה תהיה תמיד באותו סדר.
FETCH FIRST עובד מ-12c. בגרסה ישנה יותר הייתי עוטפת בתת-שאילתה ומסננת ROWNUM <= 10 מבחוץ.

## 3. Code Review

**Race condition** – הבדיקה עם AnyAsync והשמירה הן שתי פעולות נפרדות. אם שתי בקשות עם אותו eventId מגיעות ביחד, שתיהן יעברו את הבדיקה ושתיהן ישמרו ויפרסמו.
הייתי שמה unique על EventId במסד הנתונים, מכניסה ישר ותופסת את ה-DbUpdateException כסימן שזה כפול.

**השמירה והפרסום לא אטומיים** – אם SaveChangesAsync הצליח ו-PublishAsync נכשל, האירוע מסומן כמעובד אבל אף אחד לא קיבל אותו. כשה-CRM ישלח שוב הוא ייחסם ככפול, כלומר האירוע אבד. להפוך את הסדר לא עוזר, רק מקבלים כפילות במקום אובדן.
הייתי פותרת עם Outbox כמו שתיארתי בשאלה 1.

עוד דברים שהייתי מתקנת: נשמר רק ה-EventId בלי התוכן של האירוע, אין ולידציה על ה-dto, ומצב הפנייה בכלל לא מתעדכן.
