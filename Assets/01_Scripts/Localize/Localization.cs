using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace TrainDefense.Localize
{
    public static class Localization
    {
        private static LocalizeSetting _setting;

        // key 이름 → 언어코드(문자열) → 텍스트.
        // 언어코드는 TSV 헤더명을 그대로 사용한다("Korean","English","Japanese","ChineseSimplified","es-419","pt-BR" 등).
        // SystemLanguage enum으로 표현 못 하는 지역 변형(중남미 스페인어, 브라질 포르투갈어, 말레이어 등)까지 수용하기 위해 문자열 키를 쓴다.
        private static Dictionary<string, Dictionary<string, string>> _cache = new();
        private static bool _isInitialized = false;
        private static string _langCodeOverride = null;

        // TSV 헤더에서 수집한 사용 가능한 언어코드 목록(등장 순서 유지). 드롭다운 등 언어 선택 UI에서 사용.
        private static readonly List<string> _availableCodes = new();

        // RTL(오른쪽→왼쪽) 언어코드 집합. 헤더명을 SystemLanguage enum 이름으로 쓰는 경우(Arabic/Hebrew)와
        // BCP-47 코드(ar/he/fa/ur)를 모두 인식한다. 지역변형("ar-SA")은 '-' 앞 prefix로 판정한다.
        // 참고: isRightToLeftText는 글자를 오른쪽→왼쪽으로 놓기만 한다. 숫자·라틴 구간 순서와
        // 아랍어 글자 연결(contextual shaping)은 RightToLeftTextPreprocessor가 맡는다.
        private static readonly HashSet<string> _rtlCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Arabic", "Hebrew", "Persian", "Urdu",
            "ar", "he", "fa", "ur",
        };

        // 구버전: (int)SystemLanguage 저장. 신버전: 언어코드 문자열 저장.
        private const string LanguagePrefKey = "localize_language";
        private const string LangCodePrefKey = "localize_langcode";

        public static bool IsInitialized => _isInitialized;

        // 데이터에 존재하는 언어코드 목록(헤더에서 자동 수집). 시트에 언어 컬럼을 추가하면 자동 반영된다.
        public static IReadOnlyList<string> AvailableLanguageCodes => _availableCodes;

        // 현재 언어코드(문자열). override가 없으면 OS 언어를 코드로 매핑한다.
        public static string CurrentLanguageCode => _langCodeOverride ?? SystemLanguageToCode(Application.systemLanguage);

        // ── 하위 호환 API (기존 코드가 SystemLanguage로 비교/전달하던 부분 유지) ──
        public static SystemLanguage? CurrentOverride
            => _langCodeOverride == null ? (SystemLanguage?)null : CodeToSystemLanguage(_langCodeOverride);
        public static SystemLanguage CurrentLanguage => CodeToSystemLanguage(CurrentLanguageCode);

        public static LocalizeSetting Setting => _setting;
        public static event Action OnLanguageChanged;
        public static event Action OnInitialized;

        // 언어코드 직접 지정(31개 언어/지역변형 지원).
        public static void SetLanguage(string langCode)
        {
            if (string.IsNullOrEmpty(langCode)) return;
            _langCodeOverride = langCode;
            PlayerPrefs.SetString(LangCodePrefKey, langCode);
            PlayerPrefs.Save();
            OnLanguageChanged?.Invoke();
        }

        // 하위 호환: SystemLanguage로 호출하던 곳을 그대로 지원.
        public static void SetLanguage(SystemLanguage language) => SetLanguage(SystemLanguageToCode(language));

        public static void ClearLanguageOverride()
        {
            _langCodeOverride = null;
            PlayerPrefs.DeleteKey(LangCodePrefKey);
            PlayerPrefs.Save();
            OnLanguageChanged?.Invoke();
        }

        // SystemLanguage → 언어코드. TSV 헤더명과 일치하도록 enum 이름을 그대로 쓴다.
        public static string SystemLanguageToCode(SystemLanguage lang) => lang.ToString();

        // 언어코드 → SystemLanguage(호환용). 지역변형 등 매칭 실패 시 Unknown.
        public static SystemLanguage CodeToSystemLanguage(string code)
            => Enum.TryParse(code, out SystemLanguage lang) ? lang : SystemLanguage.Unknown;

        // 주어진 언어코드가 RTL(오른쪽→왼쪽) 언어인지 판정한다.
        public static bool IsRightToLeft(string langCode)
        {
            if (string.IsNullOrEmpty(langCode)) return false;
            if (_rtlCodes.Contains(langCode)) return true;

            // "ar-SA", "fa-IR" 같은 지역변형은 '-' 앞 prefix로 판정.
            int dash = langCode.IndexOf('-');
            if (dash > 0 && _rtlCodes.Contains(langCode.Substring(0, dash))) return true;

            return false;
        }

        // 현재 언어가 RTL인지 여부. 텍스트 방향(isRightToLeftText) 동기화에 사용.
        public static bool IsCurrentRightToLeft => IsRightToLeft(CurrentLanguageCode);

        public static async UniTask InitializeAsync()
        {
            _setting = Resources.Load<LocalizeSetting>("LocalizeSetting");
            if (_setting == null)
            {
                Debug.LogError("[Localization] LocalizeSetting을 찾을 수 없습니다. Import & Bake를 먼저 실행하세요.");
                return;
            }

            if (_setting.sheets == null || _setting.sheets.Count == 0)
            {
                Debug.LogError("[Localization] 시트 설정이 없습니다. Localize Manager에서 시트를 추가하세요.");
                return;
            }

            _cache.Clear();
            _availableCodes.Clear();

            if (!_setting.useRuntimeDownload)
            {
                foreach (var sheet in _setting.sheets)
                {
                    if (sheet.bakedTextAsset == null)
                    {
                        Debug.LogWarning($"[Localization] '{sheet.sheet}' 시트의 로컬 데이터가 없습니다. Import & Bake를 실행하세요.");
                        continue;
                    }
                    ParseTSV(sheet.bakedTextAsset.text);
                }
                _isInitialized = true;
                _LoadSavedLanguage();
                Debug.Log("<color=green>[Localization] 로컬 데이터 초기화 완료</color>");
                OnInitialized?.Invoke();
                return;
            }

            try
            {
                foreach (var sheet in _setting.sheets)
                {
                    if (string.IsNullOrEmpty(sheet.sheetURL))
                    {
                        Debug.LogWarning($"[Localization] '{sheet.sheet}' 시트 URL이 비어있습니다.");
                        continue;
                    }

                    using UnityWebRequest www = UnityWebRequest.Get(sheet.sheetURL);
                    await www.SendWebRequest();

                    if (www.result != UnityWebRequest.Result.Success)
                    {
                        Debug.LogError($"[Localization] '{sheet.sheet}' 다운로드 실패: {www.error}");
                        continue;
                    }

                    ParseTSV(www.downloadHandler.text);
                }
                _isInitialized = true;
                _LoadSavedLanguage();
                Debug.Log("<color=green>[Localization] 런타임 다운로드 초기화 완료</color>");
                OnInitialized?.Invoke();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static void _LoadSavedLanguage()
        {
            // 신버전(문자열) 우선, 없으면 구버전(int SystemLanguage)에서 마이그레이션.
            if (PlayerPrefs.HasKey(LangCodePrefKey))
            {
                _langCodeOverride = PlayerPrefs.GetString(LangCodePrefKey);
            }
            else if (PlayerPrefs.HasKey(LanguagePrefKey))
            {
                _langCodeOverride = SystemLanguageToCode((SystemLanguage)PlayerPrefs.GetInt(LanguagePrefKey));
            }

            // 표 헤더에 없는 코드(예: 옛 형식 "ko")가 저장돼 있으면 폴백 언어로 떨어지므로 무시하고 기기 언어를 쓴다.
            if (_langCodeOverride != null && !_availableCodes.Contains(_langCodeOverride))
            {
                Debug.LogWarning($"[Localization] 저장된 언어코드 '{_langCodeOverride}'가 표에 없어 기기 언어로 돌아갑니다.");
                _langCodeOverride = null;
                PlayerPrefs.DeleteKey(LangCodePrefKey);
                PlayerPrefs.DeleteKey(LanguagePrefKey);
            }
        }

        private static void ParseTSV(string tsv)
        {
            string[] lines = tsv.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            if (lines.Length < 1) return;

            string[] headers = lines[0].Split('\t');
            // 컬럼 인덱스 → 언어코드(헤더명 그대로). SystemLanguage 매칭 강제하지 않아 임의 언어 추가 가능.
            var headerMap = new Dictionary<int, string>();

            for (int i = 1; i < headers.Length; i++)
            {
                string headerName = headers[i].Trim();
                if (!string.IsNullOrEmpty(headerName))
                {
                    headerMap[i] = headerName;
                    if (!_availableCodes.Contains(headerName))
                        _availableCodes.Add(headerName);
                }
            }

            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                string[] cols = lines[i].Split('\t');
                string keyName = cols[0].Trim();
                if (string.IsNullOrEmpty(keyName)) continue;

                var langDict = new Dictionary<string, string>();
                foreach (var pair in headerMap)
                {
                    if (pair.Key < cols.Length)
                        langDict[pair.Value] = cols[pair.Key];
                }
                _cache[keyName] = langDict;
            }
        }

        public static string GetByKey(string keyName)
        {
            if (!_isInitialized || string.IsNullOrEmpty(keyName)) return null;

            if (_cache.TryGetValue(keyName, out var languages))
            {
                string code = CurrentLanguageCode;
                if (languages.TryGetValue(code, out string text) && !string.IsNullOrEmpty(text)) return text;
                // 표에 없는 기기 언어는 영어로, 영어도 없으면 한국어로.
                if (languages.TryGetValue("English", out string english) && !string.IsNullOrEmpty(english)) return english;
                if (languages.TryGetValue("Korean", out string korean)) return korean;
                foreach (var val in languages.Values) return val;
            }

            return null;
        }

        // LocalizeKey enum 기반 접근 (에디터 자동완성 용도)
        public static string Get(LocalizeKey key) => GetByKey(key.ToString());
    }
}
