#!/usr/bin/env bash

read_systemd_environment_value()
{
    local environment_file="$1"
    local expected_key="$2"
    local mode="${3:-value}"

    LC_ALL=C awk -v expected_key="${expected_key}" -v mode="${mode}" '
        # Quotes are special only before the unquoted part of a value.
        function parse_value(line, newline,    i, character, escaped, trailing)
        {
            for (i = 1; i <= length(line); i++) {
                character = substr(line, i, 1)
                if (quote != "") {
                    if (character == quote) {
                        quote = ""
                    } else if (quote == "\"" && character == "\\") {
                        if (i == length(line)) {
                            # systemd only drops an escaped LF inside double quotes.
                            if (newline == "\r") {
                                value = value "\\" newline
                            }
                            return 0
                        }
                        escaped = substr(line, ++i, 1)
                        if (escaped !~ /["\\`$]/) {
                            value = value "\\"
                        }
                        value = value escaped
                    } else {
                        value = value character
                    }
                } else if (character == "\\") {
                    unquoted = 1
                    trailing = 0
                    if (i == length(line)) {
                        return 0
                    }
                    value = value substr(line, ++i, 1)
                } else if (!unquoted && character ~ /[ \t]/) {
                    continue
                } else if (!unquoted &&
                           (character == "\"" || character == "\047")) {
                    quote = character
                } else {
                    unquoted = 1
                    value = value character
                    trailing = character ~ /[ \t]/ ? trailing + 1 : 0
                }
            }

            if (quote != "") {
                value = value newline
                return 0
            }

            value = substr(value, 1, length(value) - trailing)
            return 1
        }

        function record_value()
        {
            if (tolower(key) == tolower(expected_key)) {
                matches++
                result = value
            }
        }

        function parse_line(line, newline,    equals)
        {
            if (!continued) {
                equals = index(line, "=")
                if (equals == 0 || line ~ /^[ \t]*[#;]/) {
                    return
                }

                key = substr(line, 1, equals - 1)
                sub(/^[ \t]+/, "", key)
                sub(/[ \t]+$/, "", key)
                value = ""
                unquoted = 0
                line = substr(line, equals + 1)
            }

            continued = !parse_value(line, newline)
            if (!continued) {
                record_value()
            }
        }

        {
            line = $0 "\n"
            while (match(line, /[\r\n]/)) {
                end = RSTART
                parse_line(substr(line, 1, end - 1), substr(line, end, 1))
                line = substr(line, end + 1)
            }
        }

        END {
            if (continued) {
                record_value()
            }

            if (mode == "presence") {
                if (matches > 0) {
                    print "present"
                }
                exit
            }

            if (matches > 1) {
                printf "Duplicate environment key %s (case-insensitive).\n", \
                    expected_key > "/dev/stderr"
                exit 2
            }

            if (matches == 1) {
                print result
            }
        }
    ' "${environment_file}"
}
