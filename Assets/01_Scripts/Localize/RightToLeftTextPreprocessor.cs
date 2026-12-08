using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using RTLTMPro;
using TMPro;
using UnityEngine.TextCore;

namespace TrainDefense.Localize
{
    // TMP의 isRightToLeftText는 양방향(bidi) 알고리즘 없이 문자열을 글자 순서 그대로 오른쪽→왼쪽으로 놓는다.
    // 그래서 아랍어 문장 속 숫자·라틴 단어("30$", "Free")까지 뒤집혀 보인다("$03", "eerF").
    // RTL 언어일 때만 TMP에 붙여, 숫자·라틴 구간을 미리 역순으로 바꿔 두면 TMP가 다시 뒤집어 제대로 보인다.
    // 리치 텍스트 태그(<color>, <size>, <sprite> 등)는 손대지 않는다.
    // 아랍 글자는 그 전에 낱말 안 위치에 맞는 모양으로 바꿔 둔다(_ShapeArabicLetters) — TMP는 이 모양을 스스로 고르지 않는다.
    public class RightToLeftTextPreprocessor : ITextPreprocessor
    {
        public static readonly RightToLeftTextPreprocessor Shared = new();

        private const int MAX_TAG_LENGTH = 128;
        // 모양을 바꿀 수 있는 아랍 글자 범위(함자 ء ~ 야 ي).
        private const char FIRST_ARABIC_LETTER = 'ء';
        private const char LAST_ARABIC_LETTER = 'ي';
        // RTLTMPro가 람-알레프(لا)를 한 글자로 합치고 알레프 자리에 남기는 빈 자리 표시.
        private const int MERGED_LETTER_PLACEHOLDER = 0xFFFF;

        // 숫자 앞에 붙는 기호("$30", "+5", "-5")와 뒤에 붙는 기호("30$", "5%")는 숫자와 한 덩어리로 본다.
        private const string LEADING_ATTACHED_SYMBOLS = "$+-";
        private const string TRAILING_ATTACHED_SYMBOLS = "$%";
        // 구간 안쪽에서만 허용되는 구분 기호("1,000", "1.5", "10:30", "a/b"). 구간 양 끝에 오면 구간에서 뺀다.
        private const string INNER_SEPARATORS = ".,:/ ";
        // 여는·닫는 괄호 짝. 오른쪽→왼쪽 글에서는 좌우를 바꿔 넣어야 "(+16)"이 ")+16("으로 보이지 않는다(TMP는 바꿔 주지 않는다).
        private const string BRACKET_PAIRS = "()[]{}";

        [System.ThreadStatic] private static StringBuilder _builder;
        [System.ThreadStatic] private static FastStringBuilder _plainLetters;
        [System.ThreadStatic] private static FastStringBuilder _shapedLetters;
        [System.ThreadStatic] private static int _letterBufferCapacity;
        [System.ThreadStatic] private static List<(int letterIndex, int tagStart, int tagLength)> _tagSpans;

        // 오른쪽→왼쪽으로 바꾸면서 글자 간격 조정(kern)을 끈 글자들. 다른 언어로 돌아올 때 이것만 다시 켠다(원래 꺼 둔 글자는 그대로).
        private static readonly ConditionalWeakTable<TMP_Text, object> _kerningDisabledTexts = new();
        private static readonly object _kerningDisabledMark = new();

        // 글자 컴포넌트 하나를 지금 언어의 글 방향에 맞춘다. 방향을 정하는 곳은 전부 이 메서드를 쓴다.
        public static void ApplyDirection(TMP_Text text, bool isRightToLeft)
        {
            if (text == null) return;

            text.isRightToLeftText = isRightToLeft;
            text.textPreprocessor = isRightToLeft ? Shared : null;

            // 글꼴에서 읽어 온 글자 간격 조정 값 중 '옆으로 옮기기'가 글꼴 단위 그대로 들어와(-3.6이어야 할 값이 -40),
            // 오른쪽→왼쪽 글에서는 ر·ز 같은 글자가 옆 글자 위로 밀린다. 오른쪽→왼쪽인 동안만 조정을 끈다.
            List<OTL_FeatureTag> fontFeatures = text.fontFeatures;
            if (isRightToLeft)
            {
                if (!fontFeatures.Remove(OTL_FeatureTag.kern)) return;

                text.fontFeatures = fontFeatures;
                if (!_kerningDisabledTexts.TryGetValue(text, out _)) _kerningDisabledTexts.Add(text, _kerningDisabledMark);
            }
            else if (_kerningDisabledTexts.Remove(text) && !fontFeatures.Contains(OTL_FeatureTag.kern))
            {
                fontFeatures.Add(OTL_FeatureTag.kern);
                text.fontFeatures = fontFeatures;
            }
        }

        public string PreprocessText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            _builder ??= new StringBuilder(text.Length);
            text = _ShapeArabicLetters(text);
            _builder.Clear();

            int index = 0;
            while (index < text.Length)
            {
                char current = text[index];

                if (current == '<')
                {
                    int tagEnd = _FindTagEnd(text, index);
                    if (tagEnd > index)
                    {
                        _builder.Append(text, index, tagEnd - index + 1);
                        index = tagEnd + 1;
                        continue;
                    }
                }

                if (!_IsRunCharacter(current))
                {
                    int bracketIndex = BRACKET_PAIRS.IndexOf(current);
                    _builder.Append(bracketIndex < 0 ? current : BRACKET_PAIRS[bracketIndex ^ 1]);
                    index++;
                    continue;
                }

                int runEnd = index;
                while (runEnd < text.Length && _IsRunCharacter(text[runEnd])) runEnd++;

                _AppendReversedRun(text, index, runEnd);
                index = runEnd;
            }

            return _builder.ToString();
        }

        // 아랍 글자는 낱말 안 위치(처음·가운데·끝·홀로)에 따라 모양이 다른데, TMP는 늘 홀로 쓰는 모양으로 그려 글자가 전부 떨어져 보인다.
        // 글꼴에 들어 있는 위치별 모양 글자(U+FE70~FEFF)로 미리 바꿔 둔다. 어느 모양인지 고르는 일은 RTLTMPro의 GlyphFixer에 맡긴다.
        // 태그는 낱말 사이에 끼어 있어도 이어짐을 끊지 않게 빼고 고른 뒤 제자리에 되돌린다(예: "المتبق<nobr>ي -30%</nobr>").
        // 모음 부호도 같은 이유로 빼고 고른 뒤 되돌린다(RTLTMPro TashkeelFixer). 글자 순서와 숫자는 바꾸지 않는다.
        private static string _ShapeArabicLetters(string text)
        {
            if (!_HasArabicLetter(text)) return text;

            // 두 버퍼는 늘 같은 용량으로 함께 만든다. GlyphFixer가 쓰는 FastStringBuilder.SetValue(다른 버퍼)는 상대 배열을 용량째 복사해,
            // 받는 쪽 용량이 더 작으면 예외가 난다(짧은 글 뒤에 모음 부호가 있는 글이 오면 한쪽만 커져 그 뒤 글이 연달아 깨졌다).
            // 글이 용량보다 길 때만 둘 다 새로 만들면, 아래에서 어느 쪽도 스스로 커질 일이 없어 용량이 어긋나지 않는다.
            if (_plainLetters == null || _letterBufferCapacity < text.Length)
            {
                _letterBufferCapacity = System.Math.Max(text.Length, _letterBufferCapacity * 2);
                _plainLetters = new FastStringBuilder(_letterBufferCapacity);
                _shapedLetters = new FastStringBuilder(_letterBufferCapacity);
            }

            _tagSpans ??= new List<(int letterIndex, int tagStart, int tagLength)>();
            _plainLetters.Clear();
            _tagSpans.Clear();

            int index = 0;
            while (index < text.Length)
            {
                char current = text[index];

                if (current == '<')
                {
                    int tagEnd = _FindTagEnd(text, index);
                    if (tagEnd > index)
                    {
                        _tagSpans.Add((_plainLetters.Length, index, tagEnd - index + 1));
                        index = tagEnd + 1;
                        continue;
                    }
                }

                if (char.IsHighSurrogate(current) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                {
                    _plainLetters.Append(char.ConvertToUtf32(current, text[index + 1]));
                    index += 2;
                    continue;
                }

                _plainLetters.Append(current);
                index++;
            }

            // 모음 부호를 뺐다가 같은 자리에 되돌리므로, 되돌린 뒤의 글자 자리는 태그를 뺀 원문과 그대로 맞는다.
            TashkeelFixer.RemoveTashkeel(_plainLetters);
            GlyphFixer.Fix(_plainLetters, _shapedLetters, preserveNumbers: true, farsi: false, fixTextTags: false);
            TashkeelFixer.RestoreTashkeel(_shapedLetters);

            _builder.Clear();
            int tagCursor = 0;

            for (int letterIndex = 0; letterIndex <= _shapedLetters.Length; letterIndex++)
            {
                // 람과 알레프 사이에 끼어 있던 태그는 합쳐진 글자 앞으로 당긴다. 그래야 합쳐진 글자가 태그 범위 밖으로 빠지지 않는다.
                bool isMergedLetter = letterIndex + 1 < _shapedLetters.Length && _shapedLetters.Get(letterIndex + 1) == MERGED_LETTER_PLACEHOLDER;
                int lastTagLetterIndex = isMergedLetter ? letterIndex + 1 : letterIndex;

                while (tagCursor < _tagSpans.Count && _tagSpans[tagCursor].letterIndex <= lastTagLetterIndex)
                {
                    _builder.Append(text, _tagSpans[tagCursor].tagStart, _tagSpans[tagCursor].tagLength);
                    tagCursor++;
                }

                if (letterIndex == _shapedLetters.Length) break;

                int codePoint = _shapedLetters.Get(letterIndex);
                if (codePoint == MERGED_LETTER_PLACEHOLDER) continue;

                if (codePoint > char.MaxValue)
                    _builder.Append(char.ConvertFromUtf32(codePoint));
                else
                    _builder.Append((char)codePoint);
            }

            return _builder.ToString();
        }

        private static bool _HasArabicLetter(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] >= FIRST_ARABIC_LETTER && text[i] <= LAST_ARABIC_LETTER) return true;
            }

            return false;
        }

        // [start, end) 구간에서 양 끝의 느슨한 기호를 뺀 뒤, 글자·숫자가 있으면 그 부분만 역순으로 붙인다.
        private static void _AppendReversedRun(string text, int start, int end)
        {
            int coreStart = start;
            while (coreStart < end && !_IsStrong(text[coreStart]) && LEADING_ATTACHED_SYMBOLS.IndexOf(text[coreStart]) < 0)
                coreStart++;

            int coreEnd = end;
            while (coreEnd > coreStart && !_IsStrong(text[coreEnd - 1]) && TRAILING_ATTACHED_SYMBOLS.IndexOf(text[coreEnd - 1]) < 0)
                coreEnd--;

            bool hasStrong = false;
            for (int i = coreStart; i < coreEnd; i++)
            {
                if (_IsStrong(text[i])) { hasStrong = true; break; }
            }

            if (!hasStrong)
            {
                _builder.Append(text, start, end - start);
                return;
            }

            _builder.Append(text, start, coreStart - start);
            for (int i = coreEnd - 1; i >= coreStart; i--) _builder.Append(text[i]);
            _builder.Append(text, coreEnd, end - coreEnd);
        }

        // 왼쪽→오른쪽으로 읽어야 하는 글자: RTL 문자권(히브리·아랍)이 아닌 모든 글자와 숫자. 아랍 문자권 숫자(٠~٩, ۰~۹)도 숫자는 왼쪽→오른쪽.
        private static bool _IsStrong(char c)
        {
            if (c >= '0' && c <= '9') return true;
            if (c >= '٠' && c <= '٩') return true;
            if (c >= '۰' && c <= '۹') return true;
            return char.IsLetter(c) && !_IsRightToLeftLetter(c);
        }

        // 히브리(0590~05FF)·아랍(0600~06FF, 0750~077F, 08A0~08FF)·아랍 표시형(FB1D~FDFF, FE70~FEFF) 블록.
        private static bool _IsRightToLeftLetter(char c)
        {
            return (c >= '֐' && c <= 'ۿ')
                || (c >= 'ݐ' && c <= 'ݿ')
                || (c >= 'ࢠ' && c <= 'ࣿ')
                || (c >= 'יִ' && c <= '﷿')
                || (c >= 'ﹰ' && c <= '﻿');
        }

        private static bool _IsRunCharacter(char c)
        {
            if (c == '<') return false;
            return _IsStrong(c)
                || LEADING_ATTACHED_SYMBOLS.IndexOf(c) >= 0
                || TRAILING_ATTACHED_SYMBOLS.IndexOf(c) >= 0
                || INNER_SEPARATORS.IndexOf(c) >= 0;
        }

        // '<'에서 시작하는 리치 텍스트 태그의 '>' 위치. 태그가 아니면 -1.
        private static int _FindTagEnd(string text, int openIndex)
        {
            int limit = System.Math.Min(text.Length, openIndex + MAX_TAG_LENGTH);
            if (openIndex + 1 >= limit) return -1;

            char first = text[openIndex + 1];
            if (!(char.IsLetter(first) || first == '/' || first == '#')) return -1;

            for (int i = openIndex + 1; i < limit; i++)
            {
                if (text[i] == '<') return -1;
                if (text[i] == '>') return i;
            }

            return -1;
        }
    }
}
