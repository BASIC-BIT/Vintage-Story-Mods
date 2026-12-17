export function fakeHttpExchange() {
  const requests = [];
  const record = (server, req, fields) => {
    const url = new URL(req.url, "http://fake");
    requests.push({ server, method: req.method, path: url.pathname, query: Object.fromEntries(url.searchParams), headers: req.headers, fields });
  };

  const send = (res, status, body, headers = {}) => {
    res.writeHead(status, headers);
    res.end(body);
  };
  return { requests, record, send };
}
