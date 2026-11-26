using Knowledge.Learning;

namespace Knowledge.Tests.Learning;

public sealed class PersonalDataGuardTests
{
    [Theory]
    [InlineData("Итого 85 000 ₽ за 50 лицензий", "сумма")]
    [InlineData("Стоимость 12990 руб.", "сумма")]
    [InlineData("Цена $300 за год", "сумма")]
    [InlineData("Скидка 15% действует до конца месяца", "процент")]
    [InlineData("Для вас действует скидка на продление", "персональная скидка")]
    [InlineData("Позвоните нам: +7 (495) 123-45-67", "телефон")]
    [InlineData("Звоните 8 800 100 00 00", "телефон")]
    [InlineData("Напишите на sales@softline.ru", "email")]
    [InlineData("ИНН 7701234567 указан в счёте", "ИНН")]
    [InlineData("По обращению H-0042 ответ отправлен", "номер обращения")]
    [InlineData("КП-20261126-0001 во вложении", "номер КП")]
    [InlineData("Заказ № 123456 отгружен", "номер заказа")]
    [InlineData("Поставка 15.12.2026", "дата")]
    [InlineData("Лицензия будет готова 15 декабря", "дата")]
    public void Personal_and_live_data_is_found(string text, string rule) =>
        Assert.Contains(rule, PersonalDataGuard.Check(text));

    [Theory]
    [InlineData("Ключи активации — в личном кабинете, раздел «Дистрибутивы и ключи».")]
    [InlineData("Физическое лицо может оплатить лицензию банковской картой или через СБП.")]
    [InlineData("Электронные лицензии приходят на почту в течение 1–3 рабочих дней.")]
    [InlineData("Для госзаказчиков подходят продукты из реестра российского ПО; монитор 4K не нужен.")]
    [InlineData("Скидки для образовательных учреждений согласует менеджер.")]
    public void General_knowledge_passes(string text) =>
        Assert.Empty(PersonalDataGuard.Check(text));

    [Theory]
    [InlineData("Спасибо, всё понятно!", true)]
    [InlineData("Отлично, оформляйте", true)]
    [InlineData("Мне непонятно", false)]
    [InlineData("а если ключ не пришёл", false)]
    public void Thanks_is_recognised_by_the_rules(string text, bool positive) =>
        Assert.Equal(positive, LearningModel.LooksPositive(text));

    [Theory]
    [InlineData("Это безобразие, где мой ключ?!", true)]
    [InlineData("Хочу оставить жалобу", true)]
    [InlineData("Где мой ключ?", false)]
    public void Rudeness_and_complaints_are_recognised(string text, bool negative) =>
        Assert.Equal(negative, LearningModel.LooksNegative(text));
}
