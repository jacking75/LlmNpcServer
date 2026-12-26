// json.hpp — 연동 번들을 읽을 만큼만 하는 JSON 읽기. 쓰기와 주석은 없다.

#ifndef NPC_JSON_HPP
#define NPC_JSON_HPP

#include <cctype>
#include <cstdint>
#include <cstdlib>
#include <map>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace npc::json {

class Value {
public:
    enum class Type { Null, Bool, Number, String, Array, Object };

    Type type = Type::Null;
    bool boolean = false;
    std::string text;   // 문자열 값, 또는 숫자의 원문
    std::vector<Value> items;
    std::vector<std::pair<std::string, Value>> members;   // 적힌 순서를 지킨다. 시간대 번호가 순서다

    const Value* find(const std::string& key) const {
        for (const auto& [name, value] : members)
            if (name == key) return &value;
        return nullptr;
    }

    const Value& at(const std::string& key) const {
        if (const Value* value = find(key)) return *value;
        throw std::runtime_error("번들에 '" + key + "' 가 없다");
    }

    const std::string& str() const {
        if (type != Type::String) throw std::runtime_error("번들의 값이 문자열이 아니다");
        return text;
    }

    std::int64_t integer() const { return std::strtoll(number(), nullptr, 10); }
    std::uint64_t unsigned_integer() const { return std::strtoull(number(), nullptr, 10); }
    float real() const { return std::strtof(number(), nullptr); }

private:
    const char* number() const {
        if (type != Type::Number) throw std::runtime_error("번들의 값이 숫자가 아니다");
        return text.c_str();
    }
};

class Parser {
public:
    static Value parse(const std::string& text) {
        Parser parser(text);
        // UTF-8 BOM 은 건너뛴다.
        if (text.size() >= 3 && text.compare(0, 3, "\xEF\xBB\xBF") == 0) parser.at_ = 3;
        Value value = parser.value(0);
        parser.space();
        if (parser.at_ != text.size()) parser.fail("끝난 뒤에 글자가 남았다");
        return value;
    }

private:
    explicit Parser(const std::string& text) : text_(text) {}

    [[noreturn]] void fail(const char* why) const {
        throw std::runtime_error("JSON 을 읽을 수 없다(" + std::to_string(at_) + "번째 글자): " + why);
    }

    void space() {
        while (at_ < text_.size() && std::isspace(static_cast<unsigned char>(text_[at_]))) ++at_;
    }

    char peek() {
        space();
        if (at_ >= text_.size()) fail("도중에 끝났다");
        return text_[at_];
    }

    void expect(char c) {
        if (peek() != c) fail("구조가 어긋났다");
        ++at_;
    }

    bool accept(char c) {
        if (peek() != c) return false;
        ++at_;
        return true;
    }

    Value value(int depth) {
        if (depth > 32) fail("너무 깊다");
        Value out;
        const char c = peek();
        if (c == '{') {
            out.type = Value::Type::Object;
            ++at_;
            if (accept('}')) return out;
            do {
                if (peek() != '"') fail("이름이 문자열이 아니다");
                std::string name = string();
                expect(':');
                out.members.emplace_back(std::move(name), value(depth + 1));
            } while (accept(','));
            expect('}');
        } else if (c == '[') {
            out.type = Value::Type::Array;
            ++at_;
            if (accept(']')) return out;
            do out.items.push_back(value(depth + 1));
            while (accept(','));
            expect(']');
        } else if (c == '"') {
            out.type = Value::Type::String;
            out.text = string();
        } else if (word("true")) {
            out.type = Value::Type::Bool;
            out.boolean = true;
        } else if (word("false")) {
            out.type = Value::Type::Bool;
        } else if (!word("null")) {
            out.type = Value::Type::Number;
            while (at_ < text_.size() && (std::isdigit(static_cast<unsigned char>(text_[at_])) ||
                                          std::string("+-.eE").find(text_[at_]) != std::string::npos))
                out.text += text_[at_++];
            if (out.text.empty()) fail("알 수 없는 글자다");
        }
        return out;
    }

    bool word(const char* expected) {
        const std::string w(expected);
        if (text_.compare(at_, w.size(), w) != 0) return false;
        at_ += w.size();
        return true;
    }

    std::string string() {
        std::string out;
        ++at_;
        while (true) {
            if (at_ >= text_.size()) fail("문자열이 닫히지 않았다");
            const char c = text_[at_++];
            if (c == '"') return out;
            if (c != '\\') {
                out += c;
                continue;
            }
            if (at_ >= text_.size()) fail("문자열이 닫히지 않았다");
            const char e = text_[at_++];
            switch (e) {
                case 'n': out += '\n'; break;
                case 't': out += '\t'; break;
                case 'r': out += '\r'; break;
                case 'b': out += '\b'; break;
                case 'f': out += '\f'; break;
                case 'u': escape(out); break;
                default: out += e; break;
            }
        }
    }

    // 이름에는 아스키만 쓴다. 그 밖의 \u 는 설명문에만 나오므로 짝을 맞추지 않고 '?' 로 둔다.
    void escape(std::string& out) {
        if (at_ + 4 > text_.size()) fail("\\u 가 잘렸다");
        const long code = std::strtol(text_.substr(at_, 4).c_str(), nullptr, 16);
        at_ += 4;
        out += code < 0x80 ? static_cast<char>(code) : '?';
    }

    const std::string& text_;
    std::size_t at_ = 0;
};

}  // namespace npc::json

#endif  // NPC_JSON_HPP
