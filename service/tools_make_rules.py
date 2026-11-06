import json
def C(path, op, *values): return {"path": path, "op": op, "values": list(values)}
def K(type, paths, values=(), fields=(), number=None, kinds=()):
    d = {"type": type, "paths": list(paths)}
    if kinds: d["itemKinds"] = list(kinds)
    if values: d["values"] = list(values)
    if fields: d["fields"] = list(fields)
    if number is not None: d["number"] = number
    return d
def R(id, title, src, sev, msg, when, check, unless=(), logic="All"):
    return {"id": id, "title": title, "source": f"Кунгурская ССМП, п. {src}", "severity": sev, "message": msg,
            "whenLogic": logic, "when": when, "unless": list(unless), "check": check}
MANIP = "manipulations[].name"
ACS = ["I20.0-I22.8"]
rules = [
 R("R-01","ВАШ при болевом синдроме","1","Warning","В тексте карты описана боль, но не заполнена шкала боли ВАШ.",
   [C("ai.pain","IsTrue")], K("Required",["vash"]), [C("result.code","In","28")]),
 R("R-02","ВАШ у онкологического пациента (по диагнозу)","1","Error","Диагноз из рубрики C (ЗНО), но не заполнена шкала боли ВАШ.",
   [C("diagnosis.main","StartsWith","C")], K("Required",["vash"]), [C("result.code","In","28")]),
 R("R-03","ВАШ у онкологического пациента (по анамнезу)","1","Warning","В анамнезе указано онкологическое заболевание, но не заполнена шкала боли ВАШ.",
   [C("ai.oncology","IsTrue")], K("Required",["vash"]), [C("result.code","In","28"), C("diagnosis.main","StartsWith","C")]),
 R("R-04","Описание и локализация боли","2","Warning","В тексте описана боль, но не указаны её локализация и описание (поле «Локализация боли» или локальный статус).",
   [C("ai.pain","IsTrue")], K("RequiredAny",["painLocalization","localStatus"])),
 R("R-05","Иррадиация боли при ОКС","2","Warning","При ОКС должна быть указана иррадиация боли либо её отсутствие (поле «Иррадиация боли» или локальный статус).",
   [C("diagnosis.main","InMkbRange",*ACS)], K("Contains",["localStatus"],["иррадиац"]), [C("diagnosis.main","InMkbRange","I20.1","I20.8","I20.9"), C("painIrradiation","Exists")]),
 R("R-06","Кеторол при гипертонической болезни","3","Error","При диагнозах I10 и I11 кеторол не назначается.",
   [C("diagnosis.main","InMkbRange","I10","I11")], K("NotContains",[MANIP],["кеторол"])),
 R("R-07","Анальгетики при ОРВИ","4","Error","При диагнозах J00–J21.9 не назначаются баралгин, спазган, анальгин, спазмалгон (допустимо при судорогах или рвоте).",
   [C("diagnosis.main","InMkbRange","J00-J21.9")], K("NotContains",[MANIP],["баралгин","спазган","анальгин","спазмалгон"]),
   [C("ai.seizures","IsTrue"), C("ai.vomiting","IsTrue")]),
 R("R-08","Прививочный анамнез у детей","5","Warning","Пациенту меньше 18 лет, но в анамнезе и эпиданамнезе нет сведений о прививках.",
   [C("patient.age","LessThan","18"), C("ai.vaccine","IsFalse")], K("Fail",["anamnesis","epidAnamnesis"])),
 R("R-09","Фортелизин только при I21.2","6","Error","Фортелизин применён, но основной диагноз не I21.2.",
   [C(MANIP,"Contains","фортелизин")], K("InMkbRange",["diagnosis.main"],["I21.2"])),
 R("R-10","Время и количество манипуляций","7","Error","У каждого медикамента и манипуляции должно быть время, а количество не равно 0 (расходные материалы не проверяются).",
   [C("manipulations[]","Exists")], K("EachItemFilled",["manipulations[]"],fields=["time","quantity"],kinds=["medication","procedure"])),
 R("R-11","Шкала LAMS при ОНМК","9","Error","При ОНМК (I60–I64) должна быть заполнена шкала LAMS.",
   [C("diagnosis.main","InMkbRange","I60-I64")], K("Required",["lams"])),
 R("R-12","Медорганизация при госпитализации","10","Error","При результате 11–14 должно быть указано название стационара или поликлиники.",
   [C("result.code","In","11","12","13","14")], K("Required",["result.hospital"])),
 R("R-13","Диагноз F43 не используется","11","Error","Вместо F43 следует указывать R45.7.",
   [], K("NotStartsWith",["diagnosis.main"],["F43"])),
 R("R-14","Литера W не может быть основным диагнозом","12","Error","Коды с литерой W — уточняющие, их указывают вторым диагнозом.",
   [], K("NotStartsWith",["diagnosis.main"],["W"])),
 R("R-15","Результат при констатации смерти","13","Error","При диагнозе смерти результат может быть только 19, 28 или 29.",
   [C("diagnosis.main","InMkbRange","R95-R99","I46.1","I46.9")], K("InSet",["result.code"],["19","28","29"])),
 R("R-16","Литера O у небеременных","14","Error","Пациентка не беременна — диагноз с литерой O недопустим.",
   [C("patient.pregnant","IsFalse")], K("NotStartsWith",["diagnosis.main"],["O"])),
 R("R-17","Хронология вызова","15","Warning","Нарушена последовательность времён вызова.",
   [], K("TimeOrder",["times.accepted","times.transferred","times.departure","times.arrival","times.transportStart","times.hospitalArrival","times.completed","times.returned"])),
 R("R-18","Обязательные времена вызова","15","Error","Не заполнены обязательные времена: принятие, передача бригаде, выезд, прибытие, завершение.",
   [], K("Required",["times.accepted","times.transferred","times.departure","times.arrival","times.completed"])),
 R("R-19","Кислород при инфаркте и SpO₂ > 90 %","16","Error","При инфаркте миокарда и сатурации выше 90 % кислородотерапия не показана.",
   [C("diagnosis.main","InMkbRange","I21"), C("vitals.saturation","GreaterThan","90")], K("NotContains",[MANIP],["кислород","оксигенотерап"])),
 R("R-20","Повторная ЭКГ при инфаркте","17","Error","При инфаркте миокарда должна быть повторная ЭКГ.",
   [C("diagnosis.main","InMkbRange","I21")], K("ItemCountAtLeast",["ecg[]"],number=2), [C("result.code","In","14","19","28","29")]),
 R("R-21","Обязательные поля ЭКГ","17.1","Error","У ЭКГ должны быть заполнены время, ритм, ось и ЧСС.",
   [C("ecg[]","Exists")], K("EachItemFilled",["ecg[]"],fields=["time","rhythm","axis","hr"])),
 R("R-22","Аспирин 250 мг при инфаркте","18","Error","При инфаркте миокарда должен быть назначен аспирин в суммарной дозе 250 мг.",
   [C("diagnosis.main","InMkbRange","I21")], K("ItemDoseEquals",[ "manipulations[]"],["аспирин","ацетилсалицил"],["dose"],250)),
 R("R-23","Гепарин 4000 ЕД при инфаркте","19","Error","При инфаркте миокарда должен быть назначен гепарин в дозе 4000 ЕД.",
   [C("diagnosis.main","InMkbRange","I21")], K("ItemDoseEquals",["manipulations[]"],["гепарин"],["dose"],4000)),
 R("R-24","Морфин при низком давлении","20","Error","При систолическом АД ниже 110 мм рт. ст. морфин не назначается.",
   [C("vitals.systolicBp","LessThan","110")], K("NotContains",[MANIP],["морфин"])),
 R("R-25","Воротник Шанца при ЧМТ","21","Error","При травме головы и госпитализации нужен воротник Шанца.",
   [C("diagnosis.main","InMkbRange","S02.0","S02.1","S02.7-S02.9","S06.0-S09.9"), C("result.code","In","11","13")],
   K("Contains",[MANIP],["воротник","шанц"]), [C("diagnosis.second","InMkbRange","S42.0")]),
 R("R-26","Шинирование при переломах","22","Error","При переломе конечности нужно наложение шины (шинирование).",
   [C("diagnosis.main","InMkbRange","S42-S43.0","S52-S53.1","S62-S63.7","S72-S74.9","S82-S84.8","S92-S93"), C("result.code","In","11","13","22")],
   K("Contains",[MANIP],["шин"])),
 R("R-27","Транспортировка на щите","23","Error","При травме позвоночника и таза нужна транспортировка на щите.",
   [C("diagnosis.main","InMkbRange","T09.3","S12-S14.1","S22.0","S22.9","S32"), C("result.code","In","11","13")],
   K("Contains",[MANIP],["щит"])),
 R("R-28","Повторная ЭКГ при антиаритмиках","24","Error","После введения антиаритмического препарата нужна повторная ЭКГ.",
   [C(MANIP,"Contains","метопролол","амиодарон","кордарон","анаприлин","беталок","новокаинамид","изоптин","верапамил")],
   K("ItemCountAtLeast",["ecg[]"],number=2), [C(MANIP,"Contains","отказ от экг")]),
 R("R-29","Стационар с «+» при результате 11","25","Warning","При результате 11 название стационара должно быть отмечено «+».",
   [C("result.code","Equals","11")], K("Contains",["result.hospital"],["+"])),
 R("R-30","Мониторирование в автомобиле","26","Warning","При ОКС и ОНМК в автомобиле должно проводиться мониторирование.",
   [C("diagnosis.main","InMkbRange","I21-I22.9","I64")], K("Contains",[MANIP],["монитор"]), [C("result.code","In","14","19","28","29")]),
 R("R-31","Глюкоза 5 % с амиодароном","28","Warning","Амиодарон (кордарон) вводится на 5 % глюкозе при сахаре крови ниже 20 ммоль/л.",
   [C(MANIP,"Contains","амиодарон","кордарон"), C("vitals.glucose","LessThan","20")], K("Contains",[MANIP],["глюкоз"]),
   [C("diagnosis.main","InMkbRange","I00-I09"), C("diagnosis.second","InMkbRange","I00-I09"), C(MANIP,"Contains","реанимац")]),
]
json.dump({"name":"Кунгурская ССМП — критерии контроля качества карт вызова","inconclusiveResults":["01","02","03","04","05","06","07","08","09"],"rules":rules},
          open("src/SmpValidator.Web/Config/rules.json","w",encoding="utf-8"),ensure_ascii=False,indent=2)
print(len(rules))
