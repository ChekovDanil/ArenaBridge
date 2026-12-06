"""Read public library documentation from Context7."""

import json
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import urlopen

from project_tools import ToolError


ENDPOINTS = {"search": ("libs/search", "libraryName"), "docs": ("context", "libraryId")}
MAX_BODY = 128 * 1024


def call_context7(action, args):
    endpoint, parameter = ENDPOINTS[action]
    query = {parameter: args["library"], "query": args["query"]}
    if any(not isinstance(value, str) or not value.strip() or len(value) > 500 for value in query.values()):
        raise ToolError("Укажите название библиотеки и короткий запрос.")
    try:
        with urlopen("https://context7.com/api/v2/" + endpoint + "?" + urlencode(query), timeout=12) as result:
            data = result.read(MAX_BODY + 1)
            if len(data) > MAX_BODY:
                raise ToolError("Ответ Context7 слишком большой. Уточните запрос.")
            if result.headers.get_content_type() == "application/json":
                return json.loads(data)
            return data.decode("utf-8")
    except HTTPError as error:
        raise ToolError("Context7 вернул HTTP " + str(error.code) + ". Попробуйте позже.") from None
    except (URLError, TimeoutError, ValueError):
        raise ToolError("Не удалось получить документацию Context7.") from None
